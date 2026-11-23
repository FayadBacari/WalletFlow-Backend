namespace WalletFlow.Api.BackgroundTasks;

// Les verrous des tâches de fond, un par tâche, partagés par toutes les instances de l'API sur une même base : une tâche ne fait
// jamais deux passages en même temps, même sur deux serveurs (voir RecurringBackgroundService).
public interface IBackgroundTaskLocks
{
    // Prend le verrou de cette tâche pour un passage. Renvoie null si une autre instance fait déjà ce passage. Rendre le verrou,
    // c'est libérer ce qui est renvoyé. Une base qui ne répond pas lève son erreur.
    Task<IAsyncDisposable?> TryTakeAsync(string taskName, CancellationToken cancellationToken = default);
}
