using System.Text.RegularExpressions;
using FluentValidation;
using Microsoft.Extensions.Options;
using WalletFlow.Banking.Application.Ports;
using WalletFlow.Banking.Contracts;
using WalletFlow.Banking.Domain;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Banking.Application.Cas;

// Compte affiché à l'utilisateur.
public sealed record CompteDto(Guid Id, Guid IdConnexion, string Nom, TypeCompte Type, string Devise, bool Clos);

// Connexion affichée à l'utilisateur, avec ses comptes. TentativeDoublonLe est renseignée pendant une heure
// après le refus d'une seconde connexion à la même banque : l'application propose alors de renouveler celle-ci
// (RG-CNX-05).
public sealed record ConnexionDto(
    Guid Id,
    string NomBanque,
    string CodeBanque,
    EtatConnexion Etat,
    DateTimeOffset FinConsentement,
    DateTimeOffset? DerniereSynchroLe,
    DateTimeOffset? ActualisationPossibleLe,
    bool PremierImportFini,
    DateTimeOffset? TentativeDoublonLe,
    IReadOnlyList<CompteDto> Comptes);

// Demande de connexion d'une banque ; le code est facultatif (choix sur l'écran du fournisseur).
public sealed record OuvrirConnexionRequete(string? CodeBanque);

// Écran du fournisseur à ouvrir.
public sealed record SessionConnexionDto(Uri Url, DateTimeOffset ExpireLe);

// Code de banque : lettres minuscules, chiffres et soulignés, 100 caractères au plus.
public sealed partial class ValidationOuvrirConnexion : AbstractValidator<OuvrirConnexionRequete>
{
    // Règles de la requête : une seule règle, pour que le code s'applique à chaque cas d'erreur.
    public ValidationOuvrirConnexion() =>
        RuleFor(r => r.CodeBanque).Must(c => c is null || CodeValide().IsMatch(c))
            .WithErrorCode("code-banque-invalide").WithMessage("Le code de la banque est invalide.");

    // Lettres minuscules, chiffres et soulignés, de 1 à 100.
    [GeneratedRegex("^[a-z0-9_]{1,100}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex CodeValide();
}

// Connexions bancaires de l'utilisateur courant (RG-CNX-01 à RG-CNX-10, RG-SYN-03). Les lectures sont validées
// avant chaque appel au fournisseur, et les écritures qui suivent ont leur propre transaction : aucune connexion
// à la base n'attend une réponse de Salt Edge.
public sealed class GestionConnexions(
    IDepotBanking depot,
    IUniteDeTravailBanking unite,
    IFournisseurBancaire fournisseur,
    IUtilisateurCourant utilisateur,
    IOptions<OptionsBanking> options,
    TimeProvider horloge)
{
    // Connexions et comptes de l'utilisateur.
    public async Task<IReadOnlyList<ConnexionDto>> ListerAsync(CancellationToken annulation)
    {
        var connexions = await depot.LireConnexionsAsync(annulation);
        var comptes = (await depot.LireComptesAsync(null, annulation)).ToLookup(c => c.IdConnexion);
        var maintenant = horloge.GetUtcNow();
        return connexions
            .OrderBy(c => c.CreeLe)
            .Select(c => new ConnexionDto(
                c.IdConnexion,
                c.NomBanque,
                c.CodeBanque,
                c.Etat,
                c.FinConsentement,
                c.DerniereSynchroLe,
                c.ActualisationPossibleLe,
                c.PremierImportFiniLe is not null,
                c.DoublonRecent(maintenant) ? c.TentativeDoublonLe : null,
                [.. comptes[c.IdConnexion].OrderBy(x => x.Nom, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.IdCompte).Select(EnDto)]))
            .ToList();
    }

    // Tous les comptes de l'utilisateur.
    public async Task<IReadOnlyList<CompteDto>> ListerComptesAsync(CancellationToken annulation) =>
        [.. (await depot.LireComptesAsync(null, annulation)).OrderBy(c => c.Nom, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.IdCompte).Select(EnDto)];

    // Ouvre l'écran du fournisseur. Rien n'est enregistré avant la fin réussie de la connexion (RG-CNX-04) ; la
    // limite et la banque déjà connectée sont contrôlées de nouveau à la création, sous verrou.
    public async Task<Resultat<SessionConnexionDto>> OuvrirAsync(OuvrirConnexionRequete requete, CancellationToken annulation)
    {
        var connexions = await depot.LireConnexionsAsync(annulation);
        if (connexions.Count >= SynchroniserConnexion.MaximumConnexions)
        {
            return Erreur.Conflit("limite-connexions", "Vous avez atteint la limite de 5 connexions bancaires.");
        }

        var existante = connexions.FirstOrDefault(c => string.Equals(c.CodeBanque, requete.CodeBanque, StringComparison.Ordinal));
        if (existante is not null)
        {
            return Erreur.Conflit("banque-deja-connectee", "Cette banque est déjà connectée : renouvelez la connexion existante.")
                .AvecDetail("idConnexion", existante.IdConnexion);
        }

        var client = await ObtenirClientAsync(annulation);
        var session = await fournisseur.OuvrirConnexionAsync(client.IdentifiantFournisseur, requete.CodeBanque, HistoriqueDepuis(null), annulation);
        return new SessionConnexionDto(session.Url, session.ExpireLe);
    }

    // Ouvre l'écran du fournisseur pour renouveler le consentement (RG-CNX-08) : connexion expirée, en erreur,
    // ou dont le consentement finit dans les 7 jours.
    public async Task<Resultat<SessionConnexionDto>> RenouvelerAsync(Guid idConnexion, CancellationToken annulation)
    {
        var connexion = await depot.LireConnexionAsync(idConnexion, annulation);
        await unite.ValiderAsync(annulation);
        if (connexion is null)
        {
            return Introuvable();
        }

        var maintenant = horloge.GetUtcNow();
        if (connexion.Etat == EtatConnexion.Active && !connexion.ConsentementBientotFini(maintenant))
        {
            return Erreur.Conflit("renouvellement-inutile", "Cette connexion est active et son consentement est encore valable.");
        }

        var session = await fournisseur.RenouvelerConnexionAsync(connexion.IdentifiantFournisseur, HistoriqueDepuis(connexion.DerniereSynchroLe), annulation);
        return new SessionConnexionDto(session.Url, session.ExpireLe);
    }

    // Demande une actualisation ; si la banque ne l'autorise pas encore, indique à partir de quand (RG-SYN-03).
    public async Task<Resultat> ActualiserAsync(Guid idConnexion, CancellationToken annulation)
    {
        var connexion = await depot.LireConnexionAsync(idConnexion, annulation);
        await unite.ValiderAsync(annulation);
        if (connexion is null)
        {
            return Introuvable();
        }

        if (connexion.Etat != EtatConnexion.Active)
        {
            return Erreur.Conflit("connexion-inactive", "Renouvelez d'abord cette connexion.");
        }

        if (!connexion.PeutActualiser(horloge.GetUtcNow()))
        {
            return TropTot(connexion.ActualisationPossibleLe);
        }

        var resultat = await fournisseur.ActualiserAsync(connexion.IdentifiantFournisseur, annulation);
        connexion.FixerActualisationPossible(resultat.PossibleLe);
        await unite.ValiderAsync(annulation);
        return resultat.Acceptee ? Resultat.Succes() : TropTot(resultat.PossibleLe);
    }

    // Supprime la connexion : consentement révoqué chez le fournisseur d'abord, puis comptes supprimés ici, et
    // paiements, abonnements et alertes qui en dépendent supprimés par leurs modules (RG-CNX-09). Les comptes
    // sont lus sous le verrou de la connexion : un compte créé par une synchronisation en même temps est vu.
    public async Task<Resultat> SupprimerAsync(Guid idConnexion, CancellationToken annulation)
    {
        var connexion = await depot.LireConnexionAsync(idConnexion, annulation);
        await unite.ValiderAsync(annulation);
        if (connexion is null)
        {
            return Introuvable();
        }

        await fournisseur.SupprimerConnexionAsync(connexion.IdentifiantFournisseur, annulation);
        await depot.VerrouillerConnexionAsync(idConnexion, annulation);
        var comptes = await depot.LireComptesAsync(idConnexion, annulation);
        depot.SupprimerConnexion(connexion);
        await unite.PublierAsync(new ConnexionSupprimee(utilisateur.Id.Valeur, idConnexion, [.. comptes.Select(c => c.IdCompte)]));
        await unite.ValiderAsync(annulation);
        return Resultat.Succes();
    }

    // Client de l'utilisateur chez le fournisseur, créé au premier besoin avec un identifiant opaque (RG-CNX-02).
    // Créé hors de toute transaction ; si une requête concurrente l'a enregistré la première, le client en trop
    // est supprimé. S'il ne peut pas l'être, il reste chez le fournisseur un client vide, sans connexion ni donnée.
    private async Task<ClientBancaire> ObtenirClientAsync(CancellationToken annulation)
    {
        var client = await depot.LireClientAsync(annulation);
        await unite.ValiderAsync(annulation);
        if (client is not null)
        {
            return client;
        }

        var identifiantExterne = Guid.NewGuid();
        var idClient = await fournisseur.CreerClientAsync(identifiantExterne, annulation);
        var nouveau = ClientBancaire.Creer(utilisateur.Id, idClient, identifiantExterne, horloge.GetUtcNow());
        var ajoute = await depot.AjouterClientSiAbsentAsync(nouveau, annulation);
        var enregistre = ajoute ? nouveau : await depot.LireClientAsync(annulation);
        await unite.ValiderAsync(annulation);
        if (!ajoute)
        {
            try
            {
                await fournisseur.SupprimerClientAsync(idClient, annulation);
            }
            catch (ServiceExterneIndisponibleException)
            {
                // Client vide laissé chez le fournisseur : rien de l'utilisateur n'y est rattaché.
            }
        }

        return enregistre ?? throw new InvalidOperationException("Client bancaire introuvable après sa création.");
    }

    // Début de l'historique demandé : la dernière synchronisation, sans remonter au-delà de 24 mois (RG-SYN-01, RG-CNX-08).
    private DateOnly HistoriqueDepuis(DateTimeOffset? derniereSynchro)
    {
        var limite = horloge.GetUtcNow().AddMonths(-options.Value.MoisHistorique);
        var depuis = derniereSynchro is { } d && d.AddDays(-1) > limite ? d.AddDays(-1) : limite;
        return DatesParis.Jour(depuis);
    }

    // Compte en DTO.
    private static CompteDto EnDto(Compte compte) =>
        new(compte.IdCompte, compte.IdConnexion, compte.Nom, compte.Type, compte.Devise.Code, compte.Clos);

    // Connexion introuvable (ou d'un autre utilisateur, ce qui revient au même).
    private static Erreur Introuvable() => Erreur.Introuvable("connexion-introuvable", "Connexion introuvable.");

    // Actualisation pas encore permise.
    private static Erreur TropTot(DateTimeOffset? possibleLe) =>
        Erreur.Conflit("actualisation-trop-tot", "La banque n'autorise pas encore une nouvelle actualisation.")
            .AvecDetail("possibleLe", possibleLe);
}
