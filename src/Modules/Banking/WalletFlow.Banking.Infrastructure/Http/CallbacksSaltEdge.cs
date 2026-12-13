using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using WalletFlow.Banking.Application;
using WalletFlow.Banking.Application.Ports;
using WalletFlow.Banking.Infrastructure.SaltEdge;
using WalletFlow.BuildingBlocks.Infrastructure.Http;
using WalletFlow.BuildingBlocks.Infrastructure.Journal;
using Wolverine;

namespace WalletFlow.Banking.Infrastructure.Http;

// Callbacks de Salt Edge (ADR 0004, §6) : route anonyme, signature RSA vérifiée sur l'adresse déclarée et le
// corps exact, callback trop ancien refusé, puis simple dépôt d'un message durable. Le traitement relit
// l'état chez Salt Edge : un callback rejoué ou forgé ne peut rien imposer.
public static class CallbacksSaltEdge
{
    // Types de callbacks déclarés chez Salt Edge.
    private static readonly HashSet<string> Types = new(StringComparer.Ordinal) { "success", "fail", "notify", "destroy", "consents" };

    // Taille maximale d'un callback.
    private const int TailleMaximale = 64 * 1024;

    // Déclare la route.
    public static void Mapper(IEndpointRouteBuilder routes) =>
        routes.MapPost(LimitesDebit.CheminCallbacks + "/{type}", RecevoirAsync)
            .AllowAnonymous()
            .RequireRateLimiting(LimitesDebit.Callbacks)
            .ExcludeFromDescription();

    // POST /v1/salt-edge/callbacks/{type}.
    private static async Task<IResult> RecevoirAsync(
        string type,
        HttpRequest requete,
        IOptions<OptionsSaltEdge> options,
        IRegistreBanking registre,
        IMessageBus bus,
        JournalSecurite journal,
        TimeProvider horloge,
        CancellationToken annulation)
    {
        if (!Types.Contains(type))
        {
            return TypedResults.NotFound();
        }

        var corps = await LireCorpsAsync(requete, annulation);
        if (corps is null)
        {
            journal.CallbackRejete("corps trop grand");
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var reglages = options.Value;
        var adresse = reglages.AdresseCallbacks?.TrimEnd('/') + "/" + type;
        if (reglages.AdresseCallbacks is null
            || !SignatureSaltEdge.CallbackAuthentique(reglages.CleCallbackPublique, adresse, corps, requete.Headers["Signature"]))
        {
            journal.CallbackRejete("signature absente ou invalide");
            return TypedResults.Unauthorized();
        }

        if (!Lire(corps, out var idClient, out var idConnexion, out var envoyeLe)
            || envoyeLe < horloge.GetUtcNow().AddMinutes(-reglages.AgeMaxCallbackMinutes))
        {
            journal.CallbackRejete("callback illisible ou trop ancien");
            return TypedResults.BadRequest();
        }

        // Un client inconnu est ignoré et journalisé (§6) : la réponse reste 200 pour que Salt Edge ne réessaie pas.
        var idUtilisateur = await registre.TrouverUtilisateurAsync(idClient!, annulation);
        if (idUtilisateur is null)
        {
            journal.CallbackClientInconnu(idClient!);
        }
        else if (idConnexion is not null)
        {
            await bus.PublishAsync(new CallbackRecu(idUtilisateur.Value, idConnexion, type));
        }

        return TypedResults.Ok();
    }

    // Corps brut, tel que signé ; null s'il dépasse la taille permise.
    private static async Task<string?> LireCorpsAsync(HttpRequest requete, CancellationToken annulation)
    {
        using var memoire = new MemoryStream();
        var tampon = new byte[8192];
        int lus;
        while ((lus = await requete.Body.ReadAsync(tampon, annulation)) > 0)
        {
            if (memoire.Length + lus > TailleMaximale)
            {
                return null;
            }

            await memoire.WriteAsync(tampon.AsMemory(0, lus), annulation);
        }

        return Encoding.UTF8.GetString(memoire.ToArray());
    }

    // Client, connexion et date d'envoi du callback.
    private static bool Lire(string corps, out string? idClient, out string? idConnexion, out DateTimeOffset envoyeLe)
    {
        idClient = null;
        idConnexion = null;
        envoyeLe = default;
        try
        {
            using var document = JsonDocument.Parse(corps);
            var racine = document.RootElement;
            if (!racine.TryGetProperty("data", out var donnees) || !racine.TryGetProperty("meta", out var meta)
                || !meta.TryGetProperty("time", out var temps) || !temps.TryGetDateTimeOffset(out envoyeLe))
            {
                return false;
            }

            idClient = Texte(donnees, "customer_id");
            idConnexion = Texte(donnees, "connection_id");
            return idClient is { Length: >= 1 and <= 64 } && idConnexion is null or { Length: >= 1 and <= 64 };
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Valeur texte ou numérique d'un champ.
    private static string? Texte(JsonElement element, string nom) =>
        !element.TryGetProperty(nom, out var valeur) ? null
        : valeur.ValueKind switch
        {
            JsonValueKind.String => valeur.GetString(),
            JsonValueKind.Number => valeur.GetRawText(),
            _ => null,
        };
}
