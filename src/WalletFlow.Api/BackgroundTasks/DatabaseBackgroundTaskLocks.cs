using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using WalletFlow.Infrastructure.Persistence;

namespace WalletFlow.Api.BackgroundTasks;

// Les verrous des tâches de fond, pris dans PostgreSQL (voir AdvisoryLock). La clé du verrou d'une tâche vient de son nom : toutes
// les instances de l'API calculent la même, sans réglage à partager. Un verrou impossible à prendre va au journal technique, ici :
// la base des tâches ne fait que compter l'échec du passage.
public sealed class DatabaseBackgroundTaskLocks : IBackgroundTaskLocks
{
    private readonly string connectionString;
    private readonly ILogger<DatabaseBackgroundTaskLocks> logger;

    // Reçoit la base des verrous et le journal technique.
    public DatabaseBackgroundTaskLocks(string connectionString, ILogger<DatabaseBackgroundTaskLocks> logger)
    {
        this.connectionString = connectionString;
        this.logger = logger;
    }

    // Donne la clé du verrou de cette tâche : les 8 premiers octets de l'empreinte SHA-256 de son nom.
    public static long KeyOf(string taskName)
    {
        return BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes("WalletFlow tâche de fond " + taskName)));
    }

    // Prend le verrou de cette tâche, ou renvoie null si une autre instance le tient.
    public async Task<IAsyncDisposable?> TryTakeAsync(string taskName, CancellationToken cancellationToken = default)
    {
        var taskLock = new AdvisoryLock(connectionString, KeyOf(taskName));

        try
        {
            if (await taskLock.TryAcquireAsync(cancellationToken))
            {
                return taskLock;
            }
        }
        catch (Exception exception)
        {
            await taskLock.DisposeAsync();

            if (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Le verrou de la tâche de fond {NomDeTache} ne peut pas être pris : ce passage n'a pas lieu.", taskName);
            }

            throw;
        }

        await taskLock.DisposeAsync();
        return null;
    }
}
