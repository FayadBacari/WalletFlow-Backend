namespace WalletFlow.Infrastructure.Persistence.Rows;

// Les lignes des tables où l'API garde ce qui attend entre deux requêtes, et ce que les limites comptent (MPD, migration 002).
// Ce ne sont pas des entités du Domain : seules les implémentations en base des stores et du compteur d'essais les lisent et les
// écrivent, et leurs écritures sont immédiates. EF Core les connaît pour que son modèle décrive toute la base.

// Une autorisation bancaire commencée, qui attend le retour de la banque (table autorisation_attente).
public sealed class PendingBankAuthorizationRow
{
    public string StateHash { get; set; } = string.Empty;
    public string BankName { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public Guid? RenewedConnectionId { get; set; }
    public Guid UserId { get; set; }
}

// Un essai compté par une limite de débit (table essai_limite).
public sealed class CountedAttemptRow
{
    public long Id { get; set; }
    public string KeyHash { get; set; } = string.Empty;
    public DateTime CountedAt { get; set; }
}

// Le verrou d'un domaine d'un utilisateur : ses écritures dans ce domaine passent une par une (table verrou_utilisateur).
public sealed class UserLockRow
{
    // Les stratégies d'économies : les réponses de l'utilisateur et le calcul du mois.
    public const string StrategiesDomain = "strategies";

    // Les demandes de support.
    public const string SupportDomain = "support";

    public Guid UserId { get; set; }
    public string Domain { get; set; } = string.Empty;
    public long Version { get; set; }
}
