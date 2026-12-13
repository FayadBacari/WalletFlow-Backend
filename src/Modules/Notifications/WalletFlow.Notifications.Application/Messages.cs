using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Notifications.Application;

// Une nouvelle alerte doit partir par e-mail si l'utilisateur ne l'a pas désactivé (RG-ALE-08).
public sealed record EmailAlerteDemande(Guid IdUtilisateur, Guid IdAlerte) : IMessageUtilisateur;

// Purge quotidienne des alertes de plus de 12 mois (RG-ALE-07).
[MessageSysteme]
public sealed record PurgeAlertesDemandee(DateTimeOffset Le);
