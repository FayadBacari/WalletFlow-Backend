using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Subscriptions.Application;

// Répartition du recalcul quotidien de l'activité entre tous les utilisateurs.
[MessageSysteme]
public sealed record ActiviteQuotidienneDemandee(DateTimeOffset Le);

// Recalcul de l'activité des abonnements d'un utilisateur (RG-ABO-07).
public sealed record ActiviteAbonnementsDemandee(Guid IdUtilisateur) : IMessageUtilisateur;
