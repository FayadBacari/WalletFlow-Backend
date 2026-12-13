using FluentValidation;
using Microsoft.Extensions.Options;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.Users.Application.Ports;
using WalletFlow.Users.Contracts;

namespace WalletFlow.Users.Application.Cas;

// Profil renvoyé à l'utilisateur.
public sealed record ProfilDto(
    Guid Id,
    string Email,
    string? VersionCguAcceptee,
    DateTimeOffset? CguAccepteesLe,
    string VersionCguCourante,
    bool CguAJour,
    bool AlertesEmail);

// Demande d'acceptation des CGU.
public sealed record AccepterCguRequete(string Version);

// Validation de la demande d'acceptation des CGU (mêmes bornes que la base).
public sealed class ValidationAccepterCgu : AbstractValidator<AccepterCguRequete>
{
    // Règles de la requête : une seule règle par champ, pour que le code s'applique à chaque cas d'erreur.
    public ValidationAccepterCgu() =>
        RuleFor(r => r.Version).Must(v => !string.IsNullOrWhiteSpace(v) && v.Length <= 20)
            .WithErrorCode("version-invalide").WithMessage("La version des CGU est invalide.");
}

// Demande de changement des préférences ; le choix est obligatoire, jamais déduit d'un champ absent.
public sealed record PreferencesRequete(bool? AlertesEmail);

// Validation de la demande de changement des préférences.
public sealed class ValidationPreferences : AbstractValidator<PreferencesRequete>
{
    // Règles de la requête.
    public ValidationPreferences() =>
        RuleFor(r => r.AlertesEmail).NotNull()
            .WithErrorCode("alertes-email-requis").WithMessage("Indiquez si les alertes par e-mail sont actives.");
}

// Lecture et modifications du profil de l'utilisateur courant.
public sealed class GestionProfil(
    IDepotUtilisateurs depot,
    IUniteDeTravailUsers unite,
    IOptions<OptionsCgu> cgu,
    TimeProvider horloge)
{
    private static readonly Erreur Absent = Erreur.Introuvable("profil-introuvable", "Profil introuvable.");

    // Profil de l'utilisateur courant.
    public async Task<Resultat<ProfilDto>> LireAsync(CancellationToken annulation)
    {
        var utilisateur = await depot.LireCourantAsync(annulation);
        if (utilisateur is null)
        {
            return Absent;
        }

        var version = cgu.Value.VersionCourante;
        return new ProfilDto(
            utilisateur.IdUtilisateur.Valeur,
            utilisateur.Email,
            utilisateur.VersionCgu,
            utilisateur.CguAccepteesLe,
            version,
            !utilisateur.DoitAccepterCgu(version),
            utilisateur.AlertesEmail);
    }

    // Accepte la version en vigueur des CGU (RG-USR-05).
    public async Task<Resultat> AccepterCguAsync(AccepterCguRequete requete, CancellationToken annulation)
    {
        var utilisateur = await depot.LireCourantAsync(annulation);
        if (utilisateur is null)
        {
            return Absent;
        }

        var resultat = utilisateur.AccepterCgu(requete.Version, cgu.Value.VersionCourante, horloge.GetUtcNow());
        if (resultat.EstSucces)
        {
            await unite.ValiderAsync(annulation);
        }

        return resultat;
    }

    // Change les préférences d'envoi des alertes (RG-ALE-08).
    public async Task<Resultat> ModifierPreferencesAsync(PreferencesRequete requete, CancellationToken annulation)
    {
        var utilisateur = await depot.LireCourantAsync(annulation);
        if (utilisateur is null)
        {
            return Absent;
        }

        utilisateur.ChangerAlertesEmail(requete.AlertesEmail!.Value);
        await unite.ValiderAsync(annulation);
        return Resultat.Succes();
    }

    // Demande la suppression du compte (RG-RGPD-02) ; le traitement se poursuit en arrière-plan.
    public async Task<Resultat> DemanderSuppressionAsync(DateTimeOffset authentifieLe, CancellationToken annulation)
    {
        var utilisateur = await depot.LireCourantAsync(annulation);
        if (utilisateur is null)
        {
            return Absent;
        }

        var dejaDemandee = utilisateur.SuppressionDemandee;
        var resultat = utilisateur.DemanderSuppression(authentifieLe, horloge.GetUtcNow());
        if (!resultat.EstSucces || dejaDemandee)
        {
            return resultat;
        }

        await unite.PublierAsync(new SuppressionCompteDemandee(utilisateur.IdUtilisateur.Valeur));
        await unite.ValiderAsync(annulation);
        return Resultat.Succes();
    }
}
