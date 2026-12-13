using System.Net;
using WalletFlow.BuildingBlocks.Infrastructure.Configuration;

namespace WalletFlow.Api.Socle;

// Proxys inverses dont l'API croit les en-têtes X-Forwarded-* : adresses exactes (Proxy:Adresses) ou réseaux
// en notation CIDR (Proxy:Reseaux). Sans eux, derrière un proxy, tous les clients anonymes partagent l'adresse
// du proxy et donc le même compteur de débit.
public static class Mandataires
{
    // Adresses et réseaux lus dans la configuration ; une valeur illisible arrête le démarrage.
    public static (IReadOnlyList<IPAddress> Adresses, IReadOnlyList<IPNetwork> Reseaux) Lire(IConfiguration configuration)
    {
        var adresses = (configuration.GetSection("Proxy:Adresses").Get<string[]>() ?? [])
            .Select(a => IPAddress.TryParse(a, out var adresse)
                ? adresse
                : throw new InvalidOperationException($"Proxy:Adresses : « {a} » n'est pas une adresse IP."))
            .ToList();
        var reseaux = (configuration.GetSection("Proxy:Reseaux").Get<string[]>() ?? [])
            .Select(r => IPNetwork.TryParse(r, out var reseau)
                ? reseau
                : throw new InvalidOperationException($"Proxy:Reseaux : « {r} » n'est pas un réseau CIDR (par exemple 10.0.0.0/8)."))
            .ToList();
        return (adresses, reseaux);
    }

    // Hors développement, l'API est derrière un proxy TLS : au moins une adresse ou un réseau doit être déclaré.
    public static void Verifier(IConfiguration configuration, IHostEnvironment environnement)
    {
        var (adresses, reseaux) = Lire(configuration);
        if (ConfigurationExigee.Exigee(environnement) && adresses.Count == 0 && reseaux.Count == 0)
        {
            throw new InvalidOperationException("Proxy:Adresses ou Proxy:Reseaux doit désigner le proxy inverse hors développement.");
        }
    }
}
