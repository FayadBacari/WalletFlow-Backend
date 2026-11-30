namespace WalletFlow.Domain.UsersAndSecurity;

// Session ouverte par un utilisateur, gérée côté serveur.
// Correspond à la table session du MPD (DD §4.4). Les dates sont en UTC.
// Chaque valeur se donne à la création. Ensuite, seule la date de dernière activité avance.
public class UserSession
{
    private DateTime lastActivityAt;

    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Le code de l'application crée une session par le constructeur public, qui vérifie chaque règle.
    internal UserSession()
    {
    }

    // Ouvre une session de ce compte à cette date, reconnue par l'empreinte de son jeton (SS §3).
    public UserSession(string tokenHash, Guid userId, DateTime openedAt)
    {
        Id = EntityChecks.RequireTokenHash(tokenHash, nameof(tokenHash));
        UserId = EntityChecks.RequireId(userId, nameof(userId));
        CreatedAt = openedAt;
        lastActivityAt = openedAt;
    }

    // id_session : valeur aléatoire d'au moins 128 bits, créée à chaque connexion.
    public string Id { get; internal init; } = string.Empty;

    // date_derniere_activite : la session expire après 30 minutes sans activité.
    // Donnée par l'horloge de l'application : le compilateur refuse une session créée sans elle.
    public DateTime LastActivityAt
    {
        get => lastActivityAt;
        internal init => lastActivityAt = value;
    }

    // id_utilisateur
    public Guid UserId { get; internal init; }

    // date_creation_session : la session ne dure jamais plus de 12 heures après sa création.
    public DateTime CreatedAt { get; internal init; }

    // Renvoie vrai si la session a servi il y a moins de 30 minutes, et qu'elle a été ouverte il y a moins de 12 heures (GR Auth, SS §3).
    public bool IsActiveAt(DateTime now)
    {
        return lastActivityAt + UserSessionRules.IdleTimeout > now
            && CreatedAt + UserSessionRules.AbsoluteLifetime > now;
    }

    // Renvoie vrai si la dernière activité enregistrée date d'au moins une minute : il faut alors l'écrire de nouveau.
    public bool ShouldRecordActivityAt(DateTime now)
    {
        return now - lastActivityAt >= UserSessionRules.ActivityRecordInterval;
    }

    // Note que la session vient de servir : ses 30 minutes repartent de cette date. La date ne recule jamais.
    public void RecordActivity(DateTime now)
    {
        if (now > lastActivityAt)
        {
            lastActivityAt = now;
        }
    }
}
