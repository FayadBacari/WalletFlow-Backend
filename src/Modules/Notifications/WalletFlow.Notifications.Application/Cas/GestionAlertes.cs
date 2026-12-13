using System.Globalization;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Notifications.Application.Ports;
using WalletFlow.Notifications.Domain;

namespace WalletFlow.Notifications.Application.Cas;

// Alerte affichée (RG-ALE-07).
public sealed record AlerteDto(
    Guid Id,
    TypeAlerte Type,
    Guid? IdAbonnement,
    Guid? IdConnexion,
    string Nom,
    decimal? MontantPrecedent,
    decimal? Montant,
    string? Devise,
    DateOnly? DatePrecedente,
    DateOnly? Date,
    DateTimeOffset CreeLe,
    DateTimeOffset? LueLe);

// Page d'alertes : la suite s'obtient avec le curseur Suivant ; NonLues compte toutes les alertes non lues.
public sealed record PageAlertesDto(IReadOnlyList<AlerteDto> Alertes, int NonLues, string? Suivant);

// Filtre de la liste des alertes.
public sealed record FiltreAlertes(bool NonLues, string? Curseur, int? Taille);

// Alertes de l'utilisateur : liste, lecture, suppression (RG-ALE-07).
public sealed class GestionAlertes(IDepotNotifications depot, IRequetesNotifications requetes, IUniteDeTravailNotifications unite, TimeProvider horloge)
{
    // Taille de page par défaut.
    public const int TailleParDefaut = 50;

    // Taille de page maximale.
    public const int TailleMax = 200;

    // Une page d'alertes.
    public async Task<Resultat<PageAlertesDto>> ListerAsync(FiltreAlertes filtre, CancellationToken annulation)
    {
        var taille = filtre.Taille ?? TailleParDefaut;
        if (taille is < 1 or > TailleMax)
        {
            return Erreur.Validation("taille-invalide", $"La taille de page va de 1 à {TailleMax}.");
        }

        var apres = LireCurseur(filtre.Curseur);
        if (filtre.Curseur is not null && apres is null)
        {
            return Erreur.Validation("curseur-invalide", "Le curseur est invalide.");
        }

        var (alertes, nonLues) = await requetes.ListerAsync(filtre.NonLues, apres, taille + 1, annulation);
        var page = alertes.Take(taille).ToList();
        var suivant = alertes.Count > taille ? EcrireCurseur(page[^1]) : null;
        return new PageAlertesDto(page.Select(EnDto).ToList(), nonLues, suivant);
    }

    // Marque une alerte comme lue.
    public async Task<Resultat> MarquerLueAsync(Guid idAlerte, CancellationToken annulation)
    {
        var alerte = await depot.LireAsync(idAlerte, annulation);
        if (alerte is null)
        {
            return Introuvable();
        }

        alerte.MarquerLue(horloge.GetUtcNow());
        await unite.ValiderAsync(annulation);
        return Resultat.Succes();
    }

    // Supprime une alerte.
    public async Task<Resultat> SupprimerAsync(Guid idAlerte, CancellationToken annulation)
    {
        var alerte = await depot.LireAsync(idAlerte, annulation);
        if (alerte is null)
        {
            return Introuvable();
        }

        depot.Supprimer(alerte);
        await unite.ValiderAsync(annulation);
        return Resultat.Succes();
    }

    // Alerte en DTO.
    public static AlerteDto EnDto(Alerte a) => new(
        a.IdAlerte,
        a.Type,
        a.IdAbonnement,
        a.IdConnexion,
        a.NomSujet,
        a.MontantPrecedent,
        a.Montant,
        a.Devise?.Code,
        a.DatePrecedente,
        a.DateEvenement,
        a.CreeLe,
        a.LueLe);

    // Curseur dont la clé est l'instant de création en ticks UTC ; null s'il est absent ou invalide.
    public static (DateTimeOffset CreeLe, Guid Id)? LireCurseur(string? curseur) =>
        CurseurPage.Lire(curseur) is { } lu
        && long.TryParse(lu.Cle, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
        && ticks <= DateTimeOffset.MaxValue.UtcTicks
            ? (new DateTimeOffset(ticks, TimeSpan.Zero), lu.Id)
            : null;

    // Curseur placé après l'alerte donnée.
    private static string EcrireCurseur(Alerte a) =>
        CurseurPage.Ecrire(a.CreeLe.UtcTicks.ToString(CultureInfo.InvariantCulture), a.IdAlerte);

    // Alerte introuvable.
    private static Erreur Introuvable() => Erreur.Introuvable("alerte-introuvable", "Alerte introuvable.");
}

// Suppression du compte (RG-RGPD-02) : alertes de l'utilisateur, après un enregistrement d'alerte en cours.
public sealed class SuppressionNotifications(IDepotNotifications depot, IUniteDeTravailNotifications unite) : ISuppressionDonneesUtilisateur
{
    public int Ordre => 40;

    // Supprime les données du module.
    public async Task SupprimerAsync(CancellationToken annulation)
    {
        await depot.VerrouillerAsync(annulation);
        await depot.SupprimerToutAsync(annulation);
        await unite.ValiderAsync(annulation);
    }
}

// Export des alertes (RG-RGPD-01).
public sealed class ExportAlertes(IRequetesNotifications requetes) : IExportDonneesUtilisateur
{
    public string Section => "alertes";

    // Toutes les alertes.
    public async Task<object> ExporterAsync(CancellationToken annulation) =>
        (await requetes.ToutesAsync(annulation)).Select(GestionAlertes.EnDto).ToList();
}

// Purge quotidienne des alertes de plus de 12 mois (RG-ALE-07).
public sealed class PurgerAlertes(IPurgeAlertes purge, TimeProvider horloge)
{
    // Supprime les alertes trop anciennes ; renvoie leur nombre.
    public Task<int> ExecuterAsync(CancellationToken annulation) =>
        purge.PurgerAsync(horloge.GetUtcNow().AddMonths(-Alerte.MoisConservation), annulation);
}
