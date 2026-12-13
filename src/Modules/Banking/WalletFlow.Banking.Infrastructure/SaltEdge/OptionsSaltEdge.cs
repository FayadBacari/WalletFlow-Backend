using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using WalletFlow.BuildingBlocks.Infrastructure.Configuration;

namespace WalletFlow.Banking.Infrastructure.SaltEdge;

// Réglages de Salt Edge. AppId, Secret et la clé privée de signature sont des secrets : gestionnaire de
// secrets en production, user-secrets en local, jamais dans le dépôt (§5).
public sealed class OptionsSaltEdge
{
    public const string Section = "SaltEdge";

    // Adresse de l'API v6, terminée par une barre oblique.
    [Required]
    [Url]
    public string AdresseApi { get; set; } = "https://www.saltedge.com/api/v6/";

    public string? AppId { get; set; }

    public string? Secret { get; set; }

    // Clé privée RSA (PEM) qui signe les requêtes, exigée par Salt Edge pour les clients en production.
    public string? CleSignaturePrivee { get; set; }

    // Clé publique RSA (PEM) de Salt Edge, qui authentifie les callbacks. Absente : tout callback est refusé.
    public string? CleCallbackPublique { get; set; }

    // Adresse publique des callbacks déclarée chez Salt Edge, sans le type final (…/v1/salt-edge/callbacks).
    [Url]
    public string? AdresseCallbacks { get; set; }

    // Adresse de retour vers l'application après l'écran du fournisseur.
    [Required]
    public string AdresseRetour { get; set; } = "walletflow://banque/retour";

    // Âge maximal d'un callback (meta.time) : au-delà, il est refusé comme rejoué.
    [Range(1, 1440)]
    public int AgeMaxCallbackMinutes { get; set; } = 60;
}

// Hors développement, les identifiants de l'application, la clé des callbacks et leur adresse publique sont
// exigés au démarrage (§8) : sans eux, l'API refuserait tous les callbacks sans bruit.
public sealed class ValidationOptionsSaltEdge(IHostEnvironment environnement) : IValidateOptions<OptionsSaltEdge>
{
    // Règles des options hors développement.
    public ValidateOptionsResult Validate(string? name, OptionsSaltEdge options) =>
        !ConfigurationExigee.Exigee(environnement)
            ? ValidateOptionsResult.Success
            : ConfigurationExigee.Resultat(
                ConfigurationExigee.Verifier("SaltEdge:AppId", options.AppId)
                    .Concat(ConfigurationExigee.Verifier("SaltEdge:Secret", options.Secret))
                    .Concat(ConfigurationExigee.Verifier("SaltEdge:CleCallbackPublique", options.CleCallbackPublique))
                    .Concat(ConfigurationExigee.Verifier("SaltEdge:AdresseCallbacks", options.AdresseCallbacks)));
}
