using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Banking.Application;

// Signal reçu du fournisseur pour une connexion : l'état est relu chez lui (ADR 0004).
public sealed record CallbackRecu(Guid IdUtilisateur, string IdentifiantConnexion, string Type) : IMessageUtilisateur;

// Vérification quotidienne d'une connexion : consentement et nouveaux paiements (RG-SYN-02, RG-ALE-05).
public sealed record VerificationConnexionDemandee(Guid IdUtilisateur, Guid IdConnexion) : IMessageUtilisateur;

// Relance différée d'une synchronisation trouvée occupée : elle ne relit la connexion que si le signal n'a pas
// été traité entre-temps, par exemple parce que l'application s'est arrêtée pendant la synchronisation.
public sealed record RelanceSynchroDemandee(Guid IdUtilisateur, Guid IdConnexion) : IMessageUtilisateur;

// Répartition de la vérification quotidienne entre toutes les connexions.
[MessageSysteme]
public sealed record VerificationQuotidienneDemandee(DateTimeOffset Le);
