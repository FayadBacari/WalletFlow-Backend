using System.Net;

namespace WalletFlow.Domain.UsersAndSecurity;

// Ligne du journal de sécurité.
// Correspond à la table evenement_securite du MPD (DD §4.3). Les dates sont en UTC.
public class SecurityEvent
{
    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Le code de l'application crée un événement par le constructeur public, qui vérifie chaque règle.
    internal SecurityEvent()
    {
    }

    // Crée un événement du journal (SS §11). Seule une action de l'administrateur vise un compte (DD §4.3).
    public SecurityEvent(SecurityEventType type, SecurityEventResult result, DateTime occurredAt, Guid? userId, IPAddress? ipAddress, Guid? targetUserId = null)
    {
        Type = EntityChecks.RequireDefined(type, nameof(type));
        Result = EntityChecks.RequireDefined(result, nameof(result));
        OccurredAt = occurredAt;
        UserId = EntityChecks.RequireOptionalId(userId, nameof(userId));
        IpAddress = ipAddress;

        if (targetUserId != null && type != SecurityEventType.AdminAction)
        {
            throw new ArgumentException("Seule une action de l'administrateur vise un compte.", nameof(targetUserId));
        }

        TargetUserId = EntityChecks.RequireOptionalId(targetUserId, nameof(targetUserId));
    }

    // Le même événement, une fois son compte effacé : sans identifiant de compte ni adresse IP (GR Suppression).
    public SecurityEvent WithoutAccount()
    {
        return new SecurityEvent(Type, Result, OccurredAt, null, null, TargetUserId) { Id = Id };
    }

    // La même action de l'administrateur, une fois le compte qu'elle visait effacé (DD §4.3).
    public SecurityEvent WithoutTarget()
    {
        return new SecurityEvent(Type, Result, OccurredAt, UserId, IpAddress) { Id = Id };
    }

    // id_evenement
    public Guid Id { get; internal init; } = Guid.NewGuid();

    // type_evenement
    public SecurityEventType Type { get; internal init; }

    // resultat_evenement
    public SecurityEventResult Result { get; internal init; }

    // date_evenement : l'événement est conservé 1 an, puis effacé (SS §11).
    // Donnée par l'horloge de l'application : le compilateur refuse un événement créé sans elle.
    public DateTime OccurredAt { get; internal init; }

    // adresse_ip_evenement : effacée quand le compte de l'utilisateur est supprimé.
    public IPAddress? IpAddress { get; internal init; }

    // id_utilisateur : vide pour une connexion échouée avec une adresse inconnue,
    // ou quand le compte de l'utilisateur a été supprimé.
    public Guid? UserId { get; internal init; }

    // id_utilisateur_vise : seulement pour une action de l'administrateur, le compte sur lequel il agit (SS §8, §11).
    // Vide quand ce compte est effacé.
    public Guid? TargetUserId { get; internal init; }
}
