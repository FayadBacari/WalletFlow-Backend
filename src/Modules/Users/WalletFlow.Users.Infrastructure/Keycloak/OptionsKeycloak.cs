using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using WalletFlow.BuildingBlocks.Infrastructure.Configuration;

namespace WalletFlow.Users.Infrastructure.Keycloak;

// Réglages Keycloak (ADR 0003, §3) : realm pour la validation des jetons, client de service pour la suppression.
public sealed class OptionsKeycloak
{
    public const string Section = "Keycloak";

    // Adresse du realm, par exemple https://auth.exemple.fr/realms/walletflow (émetteur des jetons).
    [Required]
    [Url]
    public string Autorite { get; set; } = string.Empty;

    // Audience exigée dans les jetons d'accès.
    [Required]
    public string Audience { get; set; } = "walletflow-api";

    // Clients du realm dont l'API accepte les jetons (revendication azp) : un jeton émis pour un autre client,
    // même avec la bonne audience, est refusé.
    public IReadOnlyList<string> ClientsAutorises { get; set; } = ["walletflow-mobile"];

    // HTTPS exigé pour lire la configuration du realm ; désactivé seulement en développement local.
    public bool HttpsObligatoire { get; set; } = true;

    // Client de service autorisé à supprimer des comptes (RG-RGPD-02).
    public string? ClientAdministration { get; set; }

    // Secret du client de service : secrets utilisateur en local, gestionnaire de secrets en production (§8).
    public string? SecretAdministration { get; set; }

    // Adresse de l'API d'administration du realm, déduite de l'autorité.
    public Uri UrlAdministration()
    {
        var autorite = Autorite.TrimEnd('/');
        var position = autorite.LastIndexOf("/realms/", StringComparison.Ordinal);
        if (position < 0)
        {
            throw new InvalidOperationException("Keycloak:Autorite doit se terminer par /realms/<realm>.");
        }

        return new Uri(autorite[..position] + "/admin" + autorite[position..]);
    }
}

// Hors développement, le client de service et son secret sont exigés au démarrage (§8, RG-RGPD-02), et
// l'autorité ne garde pas l'adresse d'exemple.
public sealed class ValidationOptionsKeycloak(IHostEnvironment environnement) : IValidateOptions<OptionsKeycloak>
{
    // Règles des options hors développement.
    public ValidateOptionsResult Validate(string? name, OptionsKeycloak options) =>
        !ConfigurationExigee.Exigee(environnement)
            ? ValidateOptionsResult.Success
            : ConfigurationExigee.Resultat(
                ConfigurationExigee.Verifier("Keycloak:Autorite", options.Autorite)
                    .Concat(ConfigurationExigee.Verifier("Keycloak:ClientAdministration", options.ClientAdministration))
                    .Concat(ConfigurationExigee.Verifier("Keycloak:SecretAdministration", options.SecretAdministration)));
}
