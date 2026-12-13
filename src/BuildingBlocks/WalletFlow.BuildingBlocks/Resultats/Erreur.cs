namespace WalletFlow.BuildingBlocks.Resultats;

// Nature d'un refus : elle décide du code HTTP renvoyé (ProblemDetails, RFC 9457).
public enum NatureErreur
{
    Validation,
    Introuvable,
    Conflit,
    Interdit,
    Indisponible,
}

// Refus métier ou technique attendu, exprimé sans exception (pattern Result).
// Le code est stable et lisible par le frontend ; le message est destiné à l'utilisateur.
public sealed record Erreur(string Code, string Message, NatureErreur Nature)
{
    public IReadOnlyDictionary<string, object?> Details { get; init; } = new Dictionary<string, object?>(StringComparer.Ordinal);

    // Donnée d'entrée invalide (400).
    public static Erreur Validation(string code, string message) => new(code, message, NatureErreur.Validation);

    // Ressource absente ou appartenant à un autre utilisateur (404, sans distinction : §7).
    public static Erreur Introuvable(string code, string message) => new(code, message, NatureErreur.Introuvable);

    // Opération incompatible avec l'état actuel (409).
    public static Erreur Conflit(string code, string message) => new(code, message, NatureErreur.Conflit);

    // Opération refusée à cet utilisateur (403).
    public static Erreur Interdit(string code, string message) => new(code, message, NatureErreur.Interdit);

    // Service extérieur indisponible (503).
    public static Erreur Indisponible(string code, string message) => new(code, message, NatureErreur.Indisponible);

    // Champs du format ProblemDetails, que la réponse remplit elle-même : un détail ne peut pas les remplacer.
    private static readonly HashSet<string> ClesReservees = new(StringComparer.OrdinalIgnoreCase) { "code", "type", "title", "status", "detail", "instance" };

    // Ajoute un détail lisible par le frontend (par exemple une date à partir de laquelle réessayer).
    public Erreur AvecDetail(string cle, object? valeur)
    {
        if (ClesReservees.Contains(cle))
        {
            throw new ArgumentException($"Le détail « {cle} » remplacerait un champ de la réponse.", nameof(cle));
        }

        var details = new Dictionary<string, object?>(Details, StringComparer.Ordinal) { [cle] = valeur };
        return this with { Details = details };
    }
}
