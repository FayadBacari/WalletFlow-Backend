using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Users.Contracts;

// La suppression du compte d'un utilisateur est demandée, par lui (RG-RGPD-02) ou pour inactivité (RG-RGPD-04).
public sealed record SuppressionCompteDemandee(Guid IdUtilisateur) : IMessageUtilisateur;

// Un utilisateur inactif depuis bientôt 24 mois doit être prévenu de la suppression de son compte (RG-RGPD-04).
public sealed record InactiviteSignalee(Guid IdUtilisateur, DateOnly SuppressionLe) : IMessageUtilisateur;
