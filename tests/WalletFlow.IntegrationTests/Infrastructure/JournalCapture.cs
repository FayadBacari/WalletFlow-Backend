using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace WalletFlow.IntegrationTests.Infrastructure;

// Ligne de journal : numéro d'événement et valeurs nommées du message.
public sealed record LigneJournal(int Evenement, IReadOnlyDictionary<string, string?> Valeurs);

// Garde les lignes d'une catégorie de journal écrites par l'API pendant les tests.
public sealed class JournalCapture(string categorie) : ILoggerProvider
{
    private readonly ConcurrentQueue<LigneJournal> _lignes = new();

    // Lignes d'un événement dont une valeur nommée vaut la valeur donnée.
    public IReadOnlyList<LigneJournal> Lignes(int evenement, string nom, string valeur) =>
        [.. _lignes.Where(l => l.Evenement == evenement && l.Valeurs.TryGetValue(nom, out var v) && v == valeur)];

    // Journal de la catégorie suivie ; les autres catégories ne sont pas gardées.
    public ILogger CreateLogger(string categoryName) =>
        categoryName == categorie ? new Enregistreur(_lignes) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    // Rien à libérer.
    public void Dispose()
    {
    }

    // Enregistre chaque ligne avec ses valeurs nommées.
    private sealed class Enregistreur(ConcurrentQueue<LigneJournal> lignes) : ILogger
    {
        // Pas de portée.
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        // Tous les niveaux sont gardés.
        public bool IsEnabled(LogLevel logLevel) => true;

        // Garde la ligne.
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var valeurs = state is IEnumerable<KeyValuePair<string, object?>> paires
                ? paires.ToDictionary(p => p.Key, p => p.Value?.ToString(), StringComparer.Ordinal)
                : new Dictionary<string, string?>(StringComparer.Ordinal);
            lignes.Enqueue(new LigneJournal(eventId.Id, valeurs));
        }
    }
}
