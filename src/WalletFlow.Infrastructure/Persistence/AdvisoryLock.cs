using Npgsql;

namespace WalletFlow.Infrastructure.Persistence;

// Un verrou consultatif de PostgreSQL, tenu par une connexion à part : sur une même base, une seule connexion le tient à la fois,
// quelle que soit l'instance de l'API. Les tâches de fond en prennent un le temps d'un passage (voir DatabaseBackgroundTaskLocks).
// Cette connexion n'entre pas dans le pool de Npgsql : la fermer rend le verrou aussitôt, au lieu de le laisser tenu par une
// connexion en réserve. PostgreSQL le rend aussi de lui-même si la connexion se perd.
public sealed class AdvisoryLock : IAsyncDisposable
{
    private readonly string connectionString;
    private readonly long key;
    private NpgsqlConnection? connection = null;

    // Reçoit la base et la clé du verrou. La connexion garde la session en vie quand rien ne passe pendant longtemps.
    public AdvisoryLock(string connectionString, long key)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            KeepAlive = 30
        };

        this.connectionString = builder.ConnectionString;
        this.key = key;
    }

    // Prend le verrou s'il est libre. Renvoie faux si une autre connexion le tient. Une base qui ne répond pas lève son erreur.
    public async Task<bool> TryAcquireAsync(CancellationToken cancellationToken = default)
    {
        await ReleaseAsync();
        var candidate = new NpgsqlConnection(connectionString);

        try
        {
            await candidate.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", candidate);
            command.Parameters.AddWithValue("key", key);

            if (await command.ExecuteScalarAsync(cancellationToken) is true)
            {
                connection = candidate;
                return true;
            }
        }
        catch
        {
            await candidate.DisposeAsync();
            throw;
        }

        await candidate.DisposeAsync();
        return false;
    }

    // Rend le verrou en fermant sa connexion.
    public async Task ReleaseAsync()
    {
        var heldConnection = connection;
        connection = null;

        if (heldConnection != null)
        {
            await heldConnection.DisposeAsync();
        }
    }

    // Rend le verrou à la fin de son usage (nom imposé par .NET).
    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync();
    }
}
