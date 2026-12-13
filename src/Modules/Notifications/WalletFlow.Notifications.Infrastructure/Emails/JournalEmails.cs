using Microsoft.Extensions.Logging;

namespace WalletFlow.Notifications.Infrastructure.Emails;

// Journal des e-mails abandonnés : l'utilisateur n'y figure que par son identifiant, jamais par son adresse (§9).
public sealed partial class JournalEmails(ILoggerFactory fabrique)
{
    public const string Categorie = "WalletFlow.Emails";

    private readonly ILogger _logger = fabrique.CreateLogger(Categorie);

    // Adresse du destinataire illisible : l'e-mail est abandonné, sans reprise.
    [LoggerMessage(EventId = 3101, Level = LogLevel.Warning, Message = "E-mail {Type} pour {IdUtilisateur} abandonné : adresse du destinataire illisible.")]
    public partial void AdresseIllisible(string type, Guid idUtilisateur);
}
