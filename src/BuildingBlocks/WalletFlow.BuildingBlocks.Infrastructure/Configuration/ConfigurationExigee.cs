using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace WalletFlow.BuildingBlocks.Infrastructure.Configuration;

// Règles des réglages hors développement (§8) : un réglage oublié en production empêche le démarrage au lieu
// de se découvrir à la première utilisation.
public static class ConfigurationExigee
{
    // Domaine réservé des valeurs d'exemple livrées dans appsettings.json, qui ne se résout jamais.
    private const string DomaineFactice = ".invalid";

    // Vrai si les réglages doivent être complets : partout sauf en développement.
    public static bool Exigee(IHostEnvironment environnement) => !environnement.IsDevelopment();

    // Vrai si l'adresse (URL ou e-mail) pointe vers le domaine des exemples.
    public static bool Factice(string? valeur)
    {
        if (string.IsNullOrWhiteSpace(valeur))
        {
            return false;
        }

        var hote = Uri.TryCreate(valeur, UriKind.Absolute, out var url) && !string.IsNullOrEmpty(url.Host)
            ? url.Host
            : valeur[(valeur.LastIndexOf('@') + 1)..];
        return hote.TrimEnd('.').EndsWith(DomaineFactice, StringComparison.OrdinalIgnoreCase);
    }

    // Résultat de validation à partir des réglages manquants ou factices, nommés par leur clé.
    public static ValidateOptionsResult Resultat(IEnumerable<string> erreurs)
    {
        var liste = erreurs.ToList();
        return liste.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(liste);
    }

    // Erreurs d'un réglage obligatoire : absent, ou adresse d'exemple.
    public static IEnumerable<string> Verifier(string cle, string? valeur)
    {
        if (string.IsNullOrWhiteSpace(valeur))
        {
            yield return cle + " est obligatoire hors développement.";
        }
        else if (Factice(valeur))
        {
            yield return cle + " garde une adresse d'exemple (.invalid) : configurez la vraie valeur.";
        }
    }
}
