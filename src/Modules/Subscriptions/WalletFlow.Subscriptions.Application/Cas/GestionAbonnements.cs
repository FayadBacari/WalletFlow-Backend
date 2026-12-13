using FluentValidation;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.Subscriptions.Application.Ports;
using WalletFlow.Subscriptions.Domain;

namespace WalletFlow.Subscriptions.Application.Cas;

// Abonnement affiché.
public sealed record AbonnementDto(
    Guid Id,
    string Nom,
    Periodicite Periodicite,
    string Devise,
    decimal MontantActuel,
    DateOnly DernierPaiementLe,
    DateOnly ProchainPaiementLe,
    Decision Decision,
    Activite Activite,
    bool AlertesPrix,
    DateTimeOffset DetecteLe);

// Montant à une date.
public sealed record MontantDate(DateOnly Date, decimal Montant);

// Détail d'un abonnement : historique des montants et prélèvements (RG-ABO-04).
public sealed record DetailAbonnementDto(AbonnementDto Abonnement, IReadOnlyList<MontantDate> Historique, IReadOnlyList<PrelevementDto> Prelevements);

// Prélèvement affiché.
public sealed record PrelevementDto(Guid IdPaiement, DateOnly Date, decimal Montant);

// Modification d'un abonnement par l'utilisateur : nom, décision, alertes de hausse de prix.
public sealed record AbonnementRequete(string? Nom, Decision? Decision, bool? AlertesPrix);

// Nom de 1 à 100 caractères, décision connue, choix des alertes donné.
public sealed class ValidationAbonnement : AbstractValidator<AbonnementRequete>
{
    // Règles de la requête.
    public ValidationAbonnement()
    {
        RuleFor(r => r.Nom).Must(n => Abonnement.NormaliserNom(n) is not null)
            .WithErrorCode("nom-invalide").WithMessage("Le nom fait de 1 à 100 caractères.");
        RuleFor(r => r.Decision).Must(d => d is { } valeur && Enum.IsDefined(valeur))
            .WithErrorCode("decision-invalide").WithMessage("La décision est AConfirmer, Confirme ou Ignore.");
        RuleFor(r => r.AlertesPrix).NotNull()
            .WithErrorCode("alertes-prix-requis").WithMessage("Indiquez si les alertes de hausse de prix sont actives.");
    }
}

// Abonnements de l'utilisateur (RG-ABO-04, RG-ABO-05, RG-ALE-04).
public sealed class GestionAbonnements(IDepotSubscriptions depot, IUniteDeTravailSubscriptions unite)
{
    // Abonnements : actifs d'abord, par prochaine échéance, puis terminés.
    public async Task<IReadOnlyList<AbonnementDto>> ListerAsync(CancellationToken annulation) =>
        Trier(await depot.LireTousAsync(annulation)).Select(EnDto).ToList();

    // Tous les abonnements avec leur détail, en deux requêtes quel que soit leur nombre (export, RG-RGPD-01).
    public async Task<IReadOnlyList<DetailAbonnementDto>> DetaillerTousAsync(CancellationToken annulation)
    {
        var abonnements = Trier(await depot.LireTousAsync(annulation)).ToList();
        var prelevements = (await depot.LirePrelevementsAsync([.. abonnements.Select(a => a.IdAbonnement)], annulation))
            .ToLookup(p => p.IdAbonnement);
        return abonnements.Select(a => Detail(a, prelevements[a.IdAbonnement])).ToList();
    }

    // Un abonnement, son historique des montants et ses prélèvements.
    public async Task<Resultat<DetailAbonnementDto>> LireAsync(Guid idAbonnement, CancellationToken annulation)
    {
        var abonnement = await depot.LireAsync(idAbonnement, annulation);
        if (abonnement is null)
        {
            return Introuvable();
        }

        return Detail(abonnement, await depot.LirePrelevementsAsync([idAbonnement], annulation));
    }

    // Renomme, confirme, ignore ou remet à confirmer un abonnement ; active ou coupe ses alertes de hausse de prix.
    public async Task<Resultat<AbonnementDto>> ModifierAsync(Guid idAbonnement, AbonnementRequete requete, CancellationToken annulation)
    {
        await depot.VerrouillerAsync(annulation);
        var abonnement = await depot.LireAsync(idAbonnement, annulation);
        if (abonnement is null)
        {
            return Introuvable();
        }

        abonnement.Modifier(requete.Nom!, requete.Decision!.Value, requete.AlertesPrix!.Value);
        await unite.ValiderAsync(annulation);
        return EnDto(abonnement);
    }

    // Ordre d'affichage : actifs d'abord, par prochaine échéance, puis terminés.
    private static IEnumerable<Abonnement> Trier(IEnumerable<Abonnement> abonnements) =>
        abonnements.OrderBy(a => a.Activite).ThenBy(a => a.ProchainPaiementLe).ThenBy(a => a.Nom, StringComparer.Ordinal);

    // Détail d'un abonnement : historique des montants et prélèvements, du plus récent au plus ancien.
    private static DetailAbonnementDto Detail(Abonnement abonnement, IEnumerable<Prelevement> rattaches)
    {
        var prelevements = rattaches.Select(p => p.EnDebit()).ToList();
        return new DetailAbonnementDto(
            EnDto(abonnement),
            Surveillance.Historique(prelevements).Select(d => new MontantDate(d.Date, d.Montant)).ToList(),
            prelevements.OrderByDescending(p => p.Date).ThenByDescending(p => p.IdPaiement).Select(p => new PrelevementDto(p.IdPaiement, p.Date, p.Montant)).ToList());
    }

    // Abonnement en DTO.
    public static AbonnementDto EnDto(Abonnement a) => new(
        a.IdAbonnement,
        a.Nom,
        a.Periodicite,
        a.Devise.Code,
        a.MontantActuel,
        a.DernierPaiementLe,
        a.ProchainPaiementLe,
        a.Decision,
        a.Activite,
        a.AlertesPrix,
        a.DetecteLe);

    // Abonnement introuvable.
    private static Erreur Introuvable() => Erreur.Introuvable("abonnement-introuvable", "Abonnement introuvable.");
}

// Suppression du compte (RG-RGPD-02) : abonnements et prélèvements de l'utilisateur.
public sealed class SuppressionSubscriptions(IDepotSubscriptions depot, IUniteDeTravailSubscriptions unite) : ISuppressionDonneesUtilisateur
{
    public int Ordre => 30;

    // Supprime les données du module, après la fin d'un traitement en cours des débits de l'utilisateur.
    public async Task SupprimerAsync(CancellationToken annulation)
    {
        await depot.VerrouillerAsync(annulation);
        await depot.SupprimerToutAsync(annulation);
        await unite.ValiderAsync(annulation);
    }
}

// Export des abonnements et de leurs prélèvements (RG-RGPD-01).
public sealed class ExportAbonnements(GestionAbonnements abonnements) : IExportDonneesUtilisateur
{
    public string Section => "abonnements";

    // Abonnements avec leur détail.
    public async Task<object> ExporterAsync(CancellationToken annulation) => await abonnements.DetaillerTousAsync(annulation);
}
