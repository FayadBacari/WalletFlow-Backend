using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Application.Security;
using WalletFlow.Domain.NotificationsAndSupport;

namespace WalletFlow.Api.Configuration;

// Le délai après lequel réessayer, que donne l'en-tête Retry-After d'un refus « trop de requêtes » (429). Pour une limite propre
// à une action, c'est la durée de sa fenêtre : passé ce délai, la limite est sûrement levée, même si elle peut l'être plus tôt
// (SS §6).
public static class RetryDelays
{
    // Téléchargement des données : 3 essais par heure et par utilisateur.
    public static readonly TimeSpan DataExport = AttemptLimits.DataExportPerUser.Window;

    // Mise à jour des comptes : 1 par minute et par utilisateur.
    public static readonly TimeSpan BankUpdate = AttemptLimits.BankUpdatePerUser.Window;

    // Demandes de support d'un utilisateur : 10 sur 24 heures glissantes.
    public static readonly TimeSpan SupportRequests = SupportRules.RequestDay;

    // Écrit un délai en secondes entières, arrondi au-dessus : réessayer au moment annoncé n'est jamais trop tôt.
    public static string InSeconds(TimeSpan delay)
    {
        var seconds = (long)Math.Ceiling(delay.TotalSeconds);

        return Math.Max(seconds, 1).ToString(CultureInfo.InvariantCulture);
    }

    // Répond « trop de requêtes » (429) à une limite propre à une action, avec son délai, au même format que les autres refus.
    public static ObjectResult AnswerTooManyRequests(this ControllerBase controller, TimeSpan delay)
    {
        controller.Response.Headers.RetryAfter = InSeconds(delay);

        return controller.Problem(statusCode: StatusCodes.Status429TooManyRequests);
    }
}
