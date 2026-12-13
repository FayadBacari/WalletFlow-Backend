using Microsoft.Extensions.Logging;

namespace WalletFlow.BuildingBlocks.Infrastructure.Journal;

// Journal de sécurité (§9) : l'utilisateur n'y figure que par son identifiant interne,
// jamais par son adresse e-mail, ses montants ou ses libellés.
public sealed partial class JournalSecurite(ILoggerFactory fabrique)
{
    private readonly ILogger _logger = fabrique.CreateLogger("WalletFlow.Securite");

    // Une connexion bancaire a été enregistrée.
    [LoggerMessage(EventId = 9001, Level = LogLevel.Information, Message = "Connexion bancaire {IdConnexion} créée pour {IdUtilisateur}.")]
    public partial void ConnexionCreee(Guid idUtilisateur, Guid idConnexion);

    // Une connexion bancaire a été renouvelée.
    [LoggerMessage(EventId = 9002, Level = LogLevel.Information, Message = "Connexion bancaire {IdConnexion} renouvelée pour {IdUtilisateur}.")]
    public partial void ConnexionRenouvelee(Guid idUtilisateur, Guid idConnexion);

    // Une connexion bancaire a été supprimée.
    [LoggerMessage(EventId = 9003, Level = LogLevel.Information, Message = "Connexion bancaire {IdConnexion} supprimée pour {IdUtilisateur}.")]
    public partial void ConnexionSupprimee(Guid idUtilisateur, Guid idConnexion);

    // La suppression d'un compte a été demandée.
    [LoggerMessage(EventId = 9004, Level = LogLevel.Information, Message = "Suppression du compte {IdUtilisateur} demandée ({Origine}).")]
    public partial void SuppressionCompteDemandee(Guid idUtilisateur, string origine);

    // La suppression d'un compte est terminée.
    [LoggerMessage(EventId = 9005, Level = LogLevel.Information, Message = "Suppression du compte {IdUtilisateur} terminée.")]
    public partial void SuppressionCompteTerminee(Guid idUtilisateur);

    // Un accès a été refusé.
    [LoggerMessage(EventId = 9006, Level = LogLevel.Warning, Message = "Accès refusé pour {IdUtilisateur} : {Motif}.")]
    public partial void AccesRefuse(Guid? idUtilisateur, string motif);

    // Un callback Salt Edge a été rejeté.
    [LoggerMessage(EventId = 9007, Level = LogLevel.Warning, Message = "Callback Salt Edge rejeté : {Motif}.")]
    public partial void CallbackRejete(string motif);

    // Une limite a été atteinte (débit, connexions, catégories, règles).
    [LoggerMessage(EventId = 9008, Level = LogLevel.Warning, Message = "Limite atteinte pour {IdUtilisateur} : {Limite}.")]
    public partial void LimiteAtteinte(Guid? idUtilisateur, string limite);

    // Un callback Salt Edge authentique visait un client que l'application ne connaît pas : il est ignoré.
    [LoggerMessage(EventId = 9009, Level = LogLevel.Warning, Message = "Callback Salt Edge ignoré : client {IdClient} inconnu.")]
    public partial void CallbackClientInconnu(string idClient);
}
