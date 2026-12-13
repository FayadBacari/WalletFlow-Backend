using System.Text.RegularExpressions;
using WalletFlow.Banking.Application.Ports;
using WalletFlow.Banking.Contracts;
using WalletFlow.Banking.Domain;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Banking.Application.Cas;

// Issue d'une synchronisation.
public enum IssueSynchro
{
    Ignoree,
    Refusee,
    BanqueDejaConnectee,
    LimiteAtteinte,
    Redemandee,
    EnCours,
    Expiree,
    Echec,
    Creee,
    Synchronisee,
}

// Issue, connexion concernée, et renouvellement effectif du consentement constaté pendant la synchronisation.
public sealed record ResultatSynchro(IssueSynchro Issue, Guid? IdConnexion = null, bool Renouvelee = false);

// Relit une connexion chez le fournisseur et en tire les conséquences : création à la fin d'une connexion
// réussie, consentement, échecs, comptes et nouveaux paiements (RG-CNX-04 à RG-CNX-11, RG-SYN-01 à RG-SYN-08).
// Les callbacks, la vérification quotidienne et les actualisations y mènent tous : un signal reçu deux fois
// ne fait que relire deux fois le même état.
// Aucune transaction ne reste ouverte pendant un appel au fournisseur : chaque écriture est une transaction
// courte. Une seule synchronisation à la fois par connexion, grâce à un bail daté que la base tient ; un signal
// reçu pendant ce temps fait repartir la synchronisation en cours une fois finie.
public sealed partial class SynchroniserConnexion(
    IDepotBanking depot,
    IUniteDeTravailBanking unite,
    IFournisseurBancaire fournisseur,
    IUtilisateurCourant utilisateur,
    TimeProvider horloge)
{
    // Nombre de paiements par message (taille des messages durables).
    public const int TaillePaquet = 500;

    // Nombre maximal de connexions d'un utilisateur (RG-CNX-03).
    public const int MaximumConnexions = 5;

    // Durée du bail, prolongé à chaque écriture : bien plus que quelques appels au fournisseur.
    public static readonly TimeSpan DureeBail = TimeSpan.FromMinutes(10);

    // Passages supplémentaires au plus quand des signaux arrivent pendant la synchronisation ; au-delà, la
    // relance différée du dernier signal fait le passage suivant.
    private const int RelancesMax = 3;

    // Délai d'une relance différée : un bail tout juste pris ou prolongé a eu le temps d'expirer.
    public static readonly TimeSpan DelaiRelance = DureeBail + TimeSpan.FromMinutes(1);

    // Synchronise la connexion du fournisseur ; une panne du fournisseur compte comme un échec, puis remonte
    // pour que le message soit repris (RG-SYN-08).
    public async Task<ResultatSynchro> ExecuterAsync(string identifiantFournisseur, CancellationToken annulation)
    {
        var client = await depot.LireClientAsync(annulation);
        var locale = client is null ? null : await depot.LireConnexionParFournisseurAsync(identifiantFournisseur, annulation);
        var bail = locale is null ? null : await depot.PrendreBailAsync(locale.IdConnexion, DureeBail, annulation);
        await unite.ValiderAsync(annulation);
        if (client is null)
        {
            return new(IssueSynchro.Ignoree);
        }

        if (locale is not null && bail is null)
        {
            return new(IssueSynchro.Redemandee, locale.IdConnexion);
        }

        var creee = false;
        if (locale is null)
        {
            var creation = await CreerAsync(client, identifiantFournisseur, annulation);
            if (creation.Bail is null)
            {
                return creation.Resultat;
            }

            (locale, bail, creee) = (creation.Connexion!, creation.Bail, creation.Resultat.Issue == IssueSynchro.Creee);
        }

        return await SynchroniserSousBailAsync(locale, bail!, creee, annulation);
    }

    // Relance différée : la connexion n'est relue que si une synchronisation est encore redemandée et que le
    // bail est libre. Si une autre synchronisation le tient encore, la relance est à reprogrammer.
    public async Task<ResultatSynchro> RelancerAsync(Guid idConnexion, CancellationToken annulation)
    {
        var locale = await depot.LireConnexionAsync(idConnexion, annulation);
        var reprise = locale is null ? null : await depot.ReprendreBailAsync(idConnexion, DureeBail, annulation);
        await unite.ValiderAsync(annulation);
        return (locale, reprise) switch
        {
            (null, _) or (_, null) => new(IssueSynchro.Ignoree),
            (_, { Bail: { } bail }) => await SynchroniserSousBailAsync(locale, bail, false, annulation),
            (_, { ToujoursRedemandee: true }) => new(IssueSynchro.Redemandee, idConnexion),
            _ => new(IssueSynchro.Ignoree, idConnexion),
        };
    }

    // Passages successifs sous bail, tant que des signaux arrivent ; le bail est rendu à la fin, ou abandonné
    // après un échec, un bail perdu ou trop de passages, pour qu'une reprise puisse le prendre aussitôt.
    // Chaque nouveau passage relit la connexion en base, car elle a pu changer pendant le précédent : sinon il
    // déciderait sur l'état chargé au premier. Le résultat garde la création et le renouvellement constatés à
    // n'importe quel passage.
    private async Task<ResultatSynchro> SynchroniserSousBailAsync(Connexion locale, BailSynchro bail, bool creee, CancellationToken annulation)
    {
        BailSynchro? detenu = bail;
        var renouvelee = false;
        var resultat = new ResultatSynchro(IssueSynchro.Ignoree, locale.IdConnexion);
        try
        {
            for (var passage = 0; passage <= RelancesMax && detenu is not null; passage++)
            {
                if (passage > 0)
                {
                    // Un bail gardé vient d'être réécrit dans cette transaction : la ligne reste verrouillée
                    // jusqu'à la validation, donc la connexion ne peut pas disparaître avant d'être relue.
                    detenu = await depot.RendreBailAsync(detenu, DureeBail, annulation);
                    if (detenu is not null)
                    {
                        await depot.RelireConnexionAsync(locale, annulation);
                    }

                    await unite.ValiderAsync(annulation);
                    if (detenu is null)
                    {
                        break;
                    }
                }

                try
                {
                    (resultat, detenu) = await PasserAsync(locale, detenu, creee, annulation);
                }
                catch (ServiceExterneIndisponibleException)
                {
                    await PublierSiAsync(locale.EnregistrerEchec(horloge.GetUtcNow()), () => EnErreur(locale));
                    await unite.ValiderAsync(annulation);
                    throw;
                }

                renouvelee |= resultat.Renouvelee;
            }

            return resultat with { Renouvelee = renouvelee };
        }
        finally
        {
            if (detenu is not null)
            {
                await depot.AbandonnerBailAsync(detenu, CancellationToken.None);
            }
        }
    }

    // Un passage : état de la connexion et du consentement chez le fournisseur, puis comptes et paiements.
    // Renvoie le bail encore détenu (null s'il a été perdu en route).
    private async Task<(ResultatSynchro Resultat, BailSynchro? Bail)> PasserAsync(Connexion locale, BailSynchro bail, bool creee, CancellationToken annulation)
    {
        var maintenant = horloge.GetUtcNow();
        var distante = await fournisseur.LireConnexionAsync(locale.IdentifiantFournisseur, annulation);
        if (distante is null)
        {
            // Connexion supprimée chez le fournisseur : comme un consentement révoqué (RG-CNX-07).
            return (await ExpirerAsync(locale, annulation), bail);
        }

        var consentement = distante.IdConsentement is null ? null : await fournisseur.LireConsentementAsync(distante.IdConsentement, locale.IdentifiantFournisseur, annulation);
        if (!ConsentementValide(distante, consentement, maintenant))
        {
            locale.FixerActualisationPossible(distante.ActualisationPossibleLe);
            return (await ExpirerAsync(locale, annulation), bail);
        }

        locale.FixerActualisationPossible(distante.ActualisationPossibleLe);
        var renouvelee = consentement!.ExpireLe is { } fin && locale.Renouveler(fin) && !creee;
        if (!distante.DerniereTentativeTerminee)
        {
            await unite.ValiderAsync(annulation);
            return (new(IssueSynchro.EnCours, locale.IdConnexion, renouvelee), bail);
        }

        if (distante.DerniereTentativeEchouee)
        {
            await PublierSiAsync(locale.EnregistrerEchec(maintenant), () => EnErreur(locale));
            await unite.ValiderAsync(annulation);
            return (new(IssueSynchro.Echec, locale.IdConnexion, renouvelee), bail);
        }

        var detenu = await ImporterAsync(locale, bail, annulation);
        if (detenu is null)
        {
            return (new(IssueSynchro.EnCours, locale.IdConnexion, renouvelee), null);
        }

        locale.EnregistrerSynchro(horloge.GetUtcNow());
        locale.TerminerPremierImport(horloge.GetUtcNow());
        await unite.ValiderAsync(annulation);
        return (new(creee ? IssueSynchro.Creee : IssueSynchro.Synchronisee, locale.IdConnexion, renouvelee), detenu);
    }

    // Connexion inconnue ici : elle est créée si elle a réussi chez le fournisseur, que la banque n'est pas déjà
    // connectée (RG-CNX-05) et que la limite de 5 n'est pas atteinte (RG-CNX-03). Le contrôle et la création se
    // font dans une transaction courte, sous le verrou des connexions de l'utilisateur ; une connexion refusée
    // est révoquée chez le fournisseur après coup, pour ne laisser aucun consentement actif et facturé.
    private async Task<(ResultatSynchro Resultat, Connexion? Connexion, BailSynchro? Bail)> CreerAsync(
        ClientBancaire client,
        string identifiant,
        CancellationToken annulation)
    {
        var maintenant = horloge.GetUtcNow();
        var distante = await fournisseur.LireConnexionAsync(identifiant, annulation);
        if (distante is null)
        {
            return (new(IssueSynchro.Expiree), null, null);
        }

        if (!string.Equals(distante.IdClient, client.IdentifiantFournisseur, StringComparison.Ordinal))
        {
            return (new(IssueSynchro.Refusee), null, null);
        }

        var consentement = distante.IdConsentement is null ? null : await fournisseur.LireConsentementAsync(distante.IdConsentement, identifiant, annulation);
        if (!ConsentementValide(distante, consentement, maintenant) || !distante.DerniereTentativeTerminee || distante.DerniereTentativeEchouee)
        {
            return (new(IssueSynchro.Ignoree), null, null);
        }

        await depot.VerrouillerConnexionsAsync(annulation);
        if (await depot.LireConnexionParFournisseurAsync(identifiant, annulation) is { } existante)
        {
            // Un signal simultané l'a créée : elle se synchronise comme une connexion connue.
            var bail = await depot.PrendreBailAsync(existante.IdConnexion, DureeBail, annulation);
            await unite.ValiderAsync(annulation);
            return bail is null ? (new(IssueSynchro.Redemandee, existante.IdConnexion), null, null) : (new(IssueSynchro.Synchronisee), existante, bail);
        }

        var refus = await RefusCreationAsync(distante.CodeBanque, maintenant, annulation);
        if (refus is not null)
        {
            await unite.ValiderAsync(annulation);
            await fournisseur.SupprimerConnexionAsync(distante.Id, annulation);
            return (refus, null, null);
        }

        var connexion = Connexion.Creer(
            Identifiants.Nouveau(horloge),
            utilisateur.Id,
            distante.Id,
            distante.CodeBanque,
            distante.NomBanque,
            consentement!.ExpireLe ?? maintenant.AddDays(180),
            maintenant);
        depot.AjouterConnexion(connexion);
        await unite.ValiderAsync(annulation);
        var nouveau = await depot.PrendreBailAsync(connexion.IdConnexion, DureeBail, annulation);
        await unite.ValiderAsync(annulation);
        return nouveau is null ? (new(IssueSynchro.Redemandee, connexion.IdConnexion), null, null) : (new(IssueSynchro.Creee), connexion, nouveau);
    }

    // Refus d'une nouvelle connexion, lu sous le verrou des connexions ; null si elle peut être créée.
    // Une seconde connexion à une banque déjà connectée laisse une trace sur la première : l'application
    // propose de la renouveler (RG-CNX-05).
    private async Task<ResultatSynchro?> RefusCreationAsync(string codeBanque, DateTimeOffset maintenant, CancellationToken annulation)
    {
        var connexions = await depot.LireConnexionsAsync(annulation);
        if (connexions.FirstOrDefault(c => string.Equals(c.CodeBanque, codeBanque, StringComparison.Ordinal)) is { } meme)
        {
            meme.SignalerTentativeDoublon(maintenant);
            return new(IssueSynchro.BanqueDejaConnectee, meme.IdConnexion);
        }

        return connexions.Count >= MaximumConnexions ? new(IssueSynchro.LimiteAtteinte) : null;
    }

    // Consentement actif et pas encore fini, sur une connexion active chez le fournisseur.
    private static bool ConsentementValide(ConnexionFournisseur distante, ConsentementFournisseur? consentement, DateTimeOffset maintenant) =>
        distante.Active && consentement is { Actif: true } && (consentement.ExpireLe is null || consentement.ExpireLe > maintenant);

    // Comptes de la connexion, puis paiements de chaque compte ouvert : comptabilisés depuis le curseur,
    // et tous ceux en attente (RG-CNX-10, RG-CNX-11, RG-SYN-04 à RG-SYN-06). Renvoie le bail encore détenu.
    private async Task<BailSynchro?> ImporterAsync(Connexion connexion, BailSynchro bail, CancellationToken annulation)
    {
        var premierImport = connexion.PremierImportFiniLe is null;
        var distants = await fournisseur.LireComptesAsync(connexion.IdentifiantFournisseur, annulation);
        var locaux = (await depot.LireComptesAsync(connexion.IdConnexion, annulation))
            .ToDictionary(c => c.IdentifiantFournisseur, StringComparer.Ordinal);
        var fournis = new HashSet<string>(StringComparer.Ordinal);
        foreach (var distant in distants)
        {
            // Un compte toujours fourni n'est jamais clos, même si sa devise est illisible.
            fournis.Add(distant.Id);
            var type = Compte.TypeDepuisNature(distant.Nature);
            if (locaux.TryGetValue(distant.Id, out var compte))
            {
                compte.MettreAJour(distant.Nom, type);
            }
            else if (Devise.TryDepuis(distant.Devise, out var devise))
            {
                compte = Compte.Creer(Identifiants.Nouveau(horloge), connexion.IdConnexion, connexion.IdUtilisateur, distant.Id, distant.Nom, type, devise, horloge.GetUtcNow());
                depot.AjouterCompte(compte);
                locaux[distant.Id] = compte;
            }
        }

        foreach (var compte in locaux.Values.Where(c => !fournis.Contains(c.IdentifiantFournisseur)))
        {
            compte.Clore();
        }

        BailSynchro? detenu = await depot.ProlongerBailAsync(bail, DureeBail, annulation);
        if (detenu is null)
        {
            return null;
        }

        await unite.ValiderAsync(annulation);
        foreach (var compte in locaux.Values.Where(c => !c.Clos))
        {
            detenu = await ImporterCompteAsync(connexion, compte, premierImport, detenu, annulation);
            if (detenu is null)
            {
                return null;
            }
        }

        return detenu;
    }

    // Paiements d'un compte, publiés par paquets, chacun validé avec le curseur atteint et le bail prolongé ;
    // le dernier paquet porte la liste des paiements en attente. La lecture repart du plus petit du curseur et
    // de l'attente la plus ancienne : un paiement en attente comptabilisé sous le même identifiant est relu.
    private async Task<BailSynchro?> ImporterCompteAsync(Connexion connexion, Compte compte, bool premierImport, BailSynchro bail, CancellationToken annulation)
    {
        BailSynchro? detenu = bail;
        var paquet = new List<PaiementBancaire>(TaillePaquet);
        string? dernier = null;
        await foreach (var transaction in fournisseur.LireTransactionsAsync(connexion.IdentifiantFournisseur, compte.IdentifiantFournisseur, compte.DebutLecture, false, annulation))
        {
            // from_id est inclusif : le paiement du curseur a déjà été publié.
            if (transaction.EnAttente || transaction.Doublon
                || string.Equals(transaction.Id, compte.CurseurTransactions, StringComparison.Ordinal)
                || Traduire(transaction) is not { } paiement)
            {
                continue;
            }

            if (Compte.ComparerIdentifiants(transaction.Id, dernier) > 0)
            {
                dernier = transaction.Id;
            }

            paquet.Add(paiement);
            if (paquet.Count == TaillePaquet)
            {
                await unite.PublierAsync(new PaiementsRecus(utilisateur.Id.Valeur, connexion.IdConnexion, compte.IdCompte, premierImport, paquet, null));
                compte.AvancerCurseur(dernier);
                detenu = await depot.ProlongerBailAsync(detenu, DureeBail, annulation);
                if (detenu is null)
                {
                    return null;
                }

                await unite.ValiderAsync(annulation);
                paquet = new List<PaiementBancaire>(TaillePaquet);
            }
        }

        var enAttente = new List<PaiementBancaire>();
        await foreach (var transaction in fournisseur.LireTransactionsAsync(connexion.IdentifiantFournisseur, compte.IdentifiantFournisseur, null, true, annulation))
        {
            if (transaction.EnAttente && !transaction.Doublon && Traduire(transaction) is { } paiement)
            {
                enAttente.Add(paiement);
            }
        }

        await unite.PublierAsync(new PaiementsRecus(utilisateur.Id.Valeur, connexion.IdConnexion, compte.IdCompte, premierImport, paquet, enAttente));
        compte.AvancerCurseur(dernier);
        compte.NoterAttentes(enAttente.Select(p => p.Identifiant));
        detenu = await depot.ProlongerBailAsync(detenu, DureeBail, annulation);
        if (detenu is not null)
        {
            await unite.ValiderAsync(annulation);
        }

        return detenu;
    }

    // Paiement du fournisseur traduit et borné aux limites de la base ; null s'il est inutilisable.
    public static PaiementBancaire? Traduire(TransactionFournisseur transaction)
    {
        if (!Devise.TryDepuis(transaction.Devise, out var devise) || transaction.Id.Length is 0 or > 64)
        {
            return null;
        }

        var origine = transaction.MontantOrigine is { } montantOrigine
            && Devise.TryDepuis(transaction.DeviseOrigine, out var deviseOrigine)
            && deviseOrigine != devise
                ? (Montant: (decimal?)montantOrigine, Devise: deviseOrigine.Code)
                : (Montant: null, Devise: null);
        var categorie = Nettoyer(transaction.Categorie, 100);
        return new PaiementBancaire(
            transaction.Id,
            transaction.DateOperation,
            transaction.Montant,
            devise.Code,
            Nettoyer(transaction.Libelle, 2000) ?? string.Empty,
            Nettoyer(transaction.IdentifiantMarchand, 200),
            origine.Montant,
            origine.Devise,
            categorie is "uncategorized" ? null : categorie,
            transaction.CodeMcc is { } mcc && Mcc().IsMatch(mcc) ? mcc : null,
            transaction.EnAttente);
    }

    // Consentement fini ou révoqué : la synchronisation s'arrête, les données restent (RG-CNX-07). L'alerte porte
    // le jour où il a pris fin : celui d'aujourd'hui s'il a été révoqué avant sa date de fin (RG-ALE-05).
    private async Task<ResultatSynchro> ExpirerAsync(Connexion connexion, CancellationToken annulation)
    {
        var maintenant = horloge.GetUtcNow();
        var finLe = connexion.FinConsentement < maintenant ? connexion.FinConsentement : maintenant;
        await PublierSiAsync(connexion.ExpirerConsentement(), () => new ConsentementExpire(
            connexion.IdUtilisateur.Valeur, connexion.IdConnexion, connexion.NomBanque, DatesParis.Jour(finLe)));
        await unite.ValiderAsync(annulation);
        return new(IssueSynchro.Expiree, connexion.IdConnexion);
    }

    // Événement de passage en erreur.
    private ConnexionEnErreur EnErreur(Connexion connexion) =>
        new(connexion.IdUtilisateur.Valeur, connexion.IdConnexion, connexion.NomBanque, DatesParis.Jour(horloge.GetUtcNow()));

    // Publie l'événement si la condition est vraie.
    private async Task PublierSiAsync<T>(bool condition, Func<T> evenement)
        where T : class
    {
        if (condition)
        {
            await unite.PublierAsync(evenement());
        }
    }

    // Texte enregistrable sans espaces superflus, coupé à la longueur permise ; null s'il est vide.
    private static string? Nettoyer(string? texte, int longueur)
    {
        var propre = texte is null ? null : Textes.Enregistrable(texte).Trim();
        return string.IsNullOrEmpty(propre) ? null : Textes.Couper(propre, longueur);
    }

    [GeneratedRegex("^[0-9]{4}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Mcc();
}
