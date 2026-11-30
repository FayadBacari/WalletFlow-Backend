using WalletFlow.Domain.NotificationsAndSupport;

namespace WalletFlow.Application.Emails;

// Accès à la file d'e-mails, gardée en base (SS §9). Implémenté dans la couche Infrastructure.
// Les méthodes « Prepare… » n'écrivent rien : voir IDatabaseUnitOfWork. Une demande préparée n'entre dans la file
// qu'avec les autres changements : un e-mail n'annonce donc jamais un changement qui n'a pas été enregistré.
public interface IEmailRequestRepository
{
    // Prépare l'entrée d'une demande dans la file.
    void PrepareRequest(EmailRequest request);

    // Donne l'identifiant de la prochaine demande à essayer, ou null s'il n'y en a pas : parmi celles dont l'heure d'essai est passée,
    // les liens et les alertes de sécurité d'abord, puis les alertes et les réponses du support, chaque groupe par ancienneté. Une
    // vague d'alertes, comme celle des suggestions du 5, ne retarde donc jamais un lien de récupération ou de déblocage (SS §9).
    Task<Guid?> FindNextDueIdAsync(DateTime now, CancellationToken cancellationToken = default);

    // Cherche une demande par son identifiant. Renvoie null si elle n'est plus dans la file.
    // La demande lue est suivie : ses essais ratés seront enregistrés.
    Task<EmailRequest?> FindAsync(Guid requestId, CancellationToken cancellationToken = default);

    // Prépare la sortie d'une demande de la file.
    void PrepareRemoval(EmailRequest request);

    // Prépare la sortie de la file des liens d'inscription qui attendent encore pour ce compte : une nouvelle inscription les
    // remplace par le sien, et le visiteur ne reçoit qu'un lien, celui qui marche. Les demandes lues sont suivies : si l'une
    // vient de partir, l'enregistrement échoue, et le passage recommence.
    Task PrepareWaitingSignupLinksRemovalAsync(Guid userId, CancellationToken cancellationToken = default);
}
