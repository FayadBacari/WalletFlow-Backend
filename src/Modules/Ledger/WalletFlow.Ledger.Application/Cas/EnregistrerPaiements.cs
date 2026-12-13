using Microsoft.Extensions.Logging;
using WalletFlow.Banking.Contracts;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Ledger.Application.Ports;
using WalletFlow.Ledger.Contracts;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.Application.Cas;

// Enregistre les paiements reçus d'une connexion (RG-SYN-04 à RG-SYN-06) : chaque paiement une seule fois,
// classé à son arrivée (RG-CLA-01), les attentes suivies jusqu'à leur comptabilisation ou leur disparition.
public sealed partial class EnregistrerPaiements(
    IDepotLedger depot,
    IUniteDeTravailLedger unite,
    IComptesBancaires comptes,
    IUtilisateurCourant utilisateur,
    TimeProvider horloge,
    ILogger<EnregistrerPaiements> logger)
{
    // Limite des montants enregistrables (numeric(19,4)).
    private const decimal MontantMax = 999_999_999_999_999m;

    // Enregistre le paquet ; un paquet d'un compte supprimé entre-temps est ignoré. L'existence du compte est lue
    // une fois les deux verrous pris : une suppression de connexion ou de compte validée avant eux est donc vue.
    public async Task ExecuterAsync(PaiementsRecus message, CancellationToken annulation)
    {
        await depot.VerrouillerCompteAsync(message.IdCompte, annulation);
        await depot.VerrouillerClassementAsync(exclusif: false, annulation);
        if (!await comptes.ExisteAsync(message.IdCompte, annulation))
        {
            return;
        }

        var maintenant = horloge.GetUtcNow();
        var reglesEtSysteme = new Classeur(
            (await depot.LireReglesAsync(annulation)).ToDictionary(r => r.CleMarchand, r => r.IdCategorie, StringComparer.Ordinal),
            await depot.LireCategoriesSystemeAsync(annulation));
        var comptabilises = message.Comptabilises.Select(p => Convertir(p, false)).OfType<DonneesBancaires>().ToList();
        var attentes = message.EnAttente?.Select(p => Convertir(p, true)).OfType<DonneesBancaires>().ToList();
        var ignores = message.Comptabilises.Count - comptabilises.Count + ((message.EnAttente?.Count ?? 0) - (attentes?.Count ?? 0));
        if (ignores > 0)
        {
            // Rien du paiement lui-même au journal (§9) : seulement le compte et le nombre.
            PaiementsIgnores(logger, message.IdCompte, ignores);
        }

        var identifiants = comptabilises.Select(d => d.Identifiant).Concat(attentes?.Select(d => d.Identifiant) ?? []).Distinct(StringComparer.Ordinal).ToList();
        var connus = (await depot.LirePaiementsAsync(message.IdCompte, identifiants, annulation))
            .ToDictionary(p => p.IdentifiantFournisseur, StringComparer.Ordinal);

        var nouveaux = new List<Paiement>();
        foreach (var donnees in comptabilises)
        {
            if (connus.TryGetValue(donnees.Identifiant, out var connu))
            {
                // Même identifiant : une attente devient comptabilisée, ou un paiement déjà connu revient.
                if (connu.Statut == StatutPaiement.EnAttente && connu.MettreAJour(donnees, maintenant))
                {
                    nouveaux.Add(connu);
                }

                continue;
            }

            var paiement = Importer(message.IdCompte, donnees, reglesEtSysteme, maintenant);
            connus[donnees.Identifiant] = paiement;
            nouveaux.Add(paiement);
        }

        var pris = await ReporterChoixGardesAsync(message.IdCompte, nouveaux, maintenant, annulation);
        if (attentes is not null)
        {
            await SuivreAttentesAsync(message.IdCompte, attentes, connus, nouveaux, pris, reglesEtSysteme, maintenant, annulation);
        }

        var debits = nouveaux.Select(EnDebit).OfType<DebitEnregistre>().ToList();
        if (debits.Count > 0)
        {
            await unite.PublierAsync(new PaiementsEnregistres(utilisateur.Id.Valeur, message.PremierImport, debits));
        }

        await unite.ValiderAsync(annulation);
    }

    // Choix gardés des attentes disparues avant l'arrivée de leur paiement comptabilisé : reportés sur les paiements
    // comptabilisés de ce paquet qui les remplacent, retirés au-delà de leur durée de garde. Renvoie les paiements
    // qui ont reçu un choix, pour qu'aucune attente ne les reprenne ensuite.
    private async Task<HashSet<Guid>> ReporterChoixGardesAsync(Guid idCompte, List<Paiement> nouveaux, DateTimeOffset maintenant, CancellationToken annulation)
    {
        var pris = new HashSet<Guid>();
        var gardes = await depot.LireChoixAttenteAsync(idCompte, annulation);
        if (gardes.Count == 0)
        {
            return pris;
        }

        var candidats = nouveaux.Where(p => p.Statut == StatutPaiement.Comptabilise && !p.ChoixManuel).ToList();
        var limite = maintenant.AddDays(-ChoixAttente.JoursDeGarde);
        foreach (var garde in gardes)
        {
            if (garde.CreeLe < limite)
            {
                depot.SupprimerChoixAttente(garde);
            }
            else if (SuiviAttentes.Remplacant(garde.Trace(), candidats, pris) is { } remplacant)
            {
                pris.Add(remplacant.IdPaiement);
                remplacant.HeriterChoix(garde, maintenant);
                depot.SupprimerChoixAttente(garde);
            }
        }

        return pris;
    }

    // Attentes du compte : mises à jour, nouvelles, et disparues (remplacées par un paiement comptabilisé ou annulées).
    // Une attente disparue sans remplaçant, sur laquelle l'utilisateur avait choisi une catégorie, laisse ce choix
    // en garde : son paiement comptabilisé peut n'arriver qu'à une synchronisation suivante.
    private async Task SuivreAttentesAsync(
        Guid idCompte,
        List<DonneesBancaires> attentes,
        Dictionary<string, Paiement> connus,
        List<Paiement> nouveaux,
        HashSet<Guid> pris,
        Classeur classeur,
        DateTimeOffset maintenant,
        CancellationToken annulation)
    {
        var actuelles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var donnees in attentes)
        {
            actuelles.Add(donnees.Identifiant);
            if (connus.TryGetValue(donnees.Identifiant, out var connu))
            {
                connu.MettreAJour(donnees, maintenant);
                continue;
            }

            connus[donnees.Identifiant] = Importer(idCompte, donnees, classeur, maintenant);
        }

        var disparues = (await depot.LireEnAttenteAsync(idCompte, annulation))
            .Where(p => p.Statut == StatutPaiement.EnAttente && !actuelles.Contains(p.IdentifiantFournisseur))
            .OrderBy(p => p.DateOperation)
            .ThenBy(p => p.IdPaiement)
            .ToList();
        if (disparues.Count == 0)
        {
            return;
        }

        var candidats = (await depot.LireComptabilisesImportesDepuisAsync(idCompte, disparues.Min(p => p.ImporteLe), annulation))
            .Concat(nouveaux.Where(p => p.Statut == StatutPaiement.Comptabilise))
            .DistinctBy(p => p.IdPaiement)
            .ToList();
        foreach (var disparue in disparues)
        {
            if (SuiviAttentes.Remplacant(disparue, candidats, pris) is { } remplacant)
            {
                pris.Add(remplacant.IdPaiement);
                remplacant.HeriterChoix(disparue, maintenant);
            }
            else if (disparue.ChoixManuel)
            {
                depot.AjouterChoixAttente(ChoixAttente.Garder(Identifiants.Nouveau(horloge), disparue, maintenant));
            }

            depot.SupprimerPaiement(disparue);
        }
    }

    // Nouveau paiement, classé par une règle ou par défaut.
    private Paiement Importer(Guid idCompte, DonneesBancaires donnees, Classeur classeur, DateTimeOffset maintenant)
    {
        var marchand = Marchand.Determiner(donnees.IdentifiantMarchand, donnees.Libelle);
        var (categorie, source) = classeur.Classer(marchand?.Cle, donnees.CategorieFournisseur, donnees.CodeMcc);
        var paiement = Paiement.Importer(Identifiants.Nouveau(horloge), idCompte, utilisateur.Id, donnees, categorie, source, maintenant);
        depot.AjouterPaiement(paiement);
        return paiement;
    }

    // Paiement de Banking vérifié et borné ; null s'il ne peut pas être enregistré.
    public static DonneesBancaires? Convertir(PaiementBancaire p, bool enAttente)
    {
        if (!Devise.TryDepuis(p.Devise, out var devise) || p.Identifiant.Length is 0 or > 64 || Math.Abs(p.Montant) > MontantMax)
        {
            return null;
        }

        var origine = p.MontantOrigine is { } montant && Math.Abs(montant) <= MontantMax && Devise.TryDepuis(p.DeviseOrigine, out var deviseOrigine)
            ? (Montant: (decimal?)Math.Round(montant, 4, MidpointRounding.ToEven), Devise: (Devise?)deviseOrigine)
            : (Montant: null, Devise: null);
        return new DonneesBancaires(
            p.Identifiant,
            p.DateOperation,
            Math.Round(p.Montant, 4, MidpointRounding.ToEven),
            devise,
            Textes.Couper(p.Libelle, 2000),
            p.IdentifiantMarchand,
            origine.Montant,
            origine.Devise,
            p.CategorieFournisseur is { Length: >= 1 and <= 100 } categorie ? categorie : null,
            p.CodeMcc is { Length: 4 } mcc && mcc.All(char.IsAsciiDigit) ? mcc : null,
            enAttente);
    }

    // Débit comptabilisé d'un marchand connu, pour la détection des abonnements ; null sinon.
    public static DebitEnregistre? EnDebit(Paiement p) =>
        p.Statut == StatutPaiement.Comptabilise && p.Montant < 0 && p.CleMarchand is not null
            ? new DebitEnregistre(
                p.IdPaiement,
                p.CleMarchand,
                p.NomMarchand!,
                p.DateOperation,
                Math.Abs(p.MontantOrigine ?? p.Montant),
                (p.DeviseOrigine ?? p.Devise).Code,
                p.ImporteLe)
            : null;

    [LoggerMessage(EventId = 3001, Level = LogLevel.Warning, Message = "Paquet du compte {IdCompte} : {Nombre} paiement(s) ignoré(s), hors des bornes enregistrables.")]
    private static partial void PaiementsIgnores(ILogger logger, Guid idCompte, int nombre);
}

// Suppression des paiements d'une connexion supprimée (RG-CNX-09) ; catégories et règles restent.
public sealed class SupprimerPaiementsConnexion(IDepotLedger depot, IUniteDeTravailLedger unite, IUtilisateurCourant utilisateur)
{
    // Supprime les paiements des comptes de la connexion et prévient la détection des abonnements.
    public async Task ExecuterAsync(ConnexionSupprimee message, CancellationToken annulation)
    {
        foreach (var idCompte in message.IdComptes.Order())
        {
            await depot.VerrouillerCompteAsync(idCompte, annulation);
        }

        var supprimes = await depot.SupprimerPaiementsDesComptesAsync(message.IdComptes, annulation);
        foreach (var paquet in supprimes.Chunk(1000))
        {
            await unite.PublierAsync(new PaiementsSupprimes(utilisateur.Id.Valeur, paquet));
        }

        await unite.ValiderAsync(annulation);
    }
}

// Suppression du compte (RG-RGPD-02) : paiements, règles et catégories de l'utilisateur.
public sealed class SuppressionLedger(IDepotLedger depot, IUniteDeTravailLedger unite) : ISuppressionDonneesUtilisateur
{
    public int Ordre => 20;

    // Supprime les données du module, après la fin des imports en cours (verrou exclusif) : un import plus
    // tardif voit que Banking a déjà supprimé ses comptes et s'arrête.
    public async Task SupprimerAsync(CancellationToken annulation)
    {
        await depot.VerrouillerClassementAsync(exclusif: true, annulation);
        await depot.SupprimerToutAsync(annulation);
        await unite.ValiderAsync(annulation);
    }
}

// Export des paiements (RG-RGPD-01).
public sealed class ExportPaiements(IRequetesLedger requetes) : IExportDonneesUtilisateur
{
    public string Section => "paiements";

    // Tous les paiements.
    public async Task<object> ExporterAsync(CancellationToken annulation) =>
        (await requetes.TousLesPaiementsAsync(annulation)).Select(GestionPaiements.EnDto).ToList();
}

// Export des catégories de l'utilisateur (RG-RGPD-01).
public sealed class ExportCategories(GestionCategories categories) : IExportDonneesUtilisateur
{
    public string Section => "categories";

    // Catégories de l'utilisateur (sans les catégories système).
    public async Task<object> ExporterAsync(CancellationToken annulation) =>
        (await categories.ListerAsync(annulation)).Where(c => !c.EstSysteme).ToList();
}

// Choix gardé d'une attente disparue, dans l'export.
public sealed record ChoixAttenteDto(Guid Id, Guid IdCompte, DateOnly DateOperation, decimal Montant, string Devise, string? CleMarchand, Guid IdCategorie, DateTimeOffset CreeLe);

// Export des choix gardés des attentes disparues (RG-RGPD-01).
public sealed class ExportChoixAttente(IRequetesLedger requetes) : IExportDonneesUtilisateur
{
    public string Section => "choixEnAttente";

    // Tous les choix gardés.
    public async Task<object> ExporterAsync(CancellationToken annulation) =>
        (await requetes.TousLesChoixAttenteAsync(annulation))
            .Select(c => new ChoixAttenteDto(c.IdChoix, c.IdCompte, c.DateOperation, c.Montant, c.Devise.Code, c.CleMarchand, c.IdCategorie, c.CreeLe))
            .ToList();
}

// Export des règles de classement (RG-RGPD-01).
public sealed class ExportRegles(GestionRegles regles) : IExportDonneesUtilisateur
{
    public string Section => "regles";

    // Règles de l'utilisateur.
    public async Task<object> ExporterAsync(CancellationToken annulation) => await regles.ListerAsync(annulation);
}
