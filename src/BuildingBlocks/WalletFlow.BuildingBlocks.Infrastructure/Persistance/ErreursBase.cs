using Microsoft.EntityFrameworkCore;
using Npgsql;
using WalletFlow.BuildingBlocks.Resultats;

namespace WalletFlow.BuildingBlocks.Infrastructure.Persistance;

// Traduit les refus de la base en erreurs métier, sans jamais exposer de détail technique (§7).
// Les refus sont reconnus au nom de contrainte que porte chaque RAISE du MPD, jamais au texte du message.
public static class ErreursBase
{
    // Contraintes et refus nommés des déclencheurs du MPD, traduits en codes stables.
    private static readonly Dictionary<string, Erreur> ContraintesConnues = new(StringComparer.Ordinal)
    {
        ["categorie_limite"] = Erreur.Conflit("limite-categories", "Vous avez atteint la limite de 100 catégories."),
        ["regle_limite"] = Erreur.Conflit("limite-regles", "Vous avez atteint la limite de 500 règles de classement."),
        ["connexion_limite"] = Erreur.Conflit("limite-connexions", "Vous avez atteint la limite de 5 connexions bancaires."),
        ["categorie_deux_niveaux"] = Erreur.Conflit("niveaux-categories", "Les catégories ont deux niveaux au plus."),
        ["categorie_a_classer_sans_enfant"] = Erreur.Conflit("a-classer-sans-sous-categorie", "« À classer » ne peut pas avoir de sous-catégorie."),
        ["categorie_parent_premier_niveau"] = Erreur.Conflit("categorie-avec-sous-categories", "Une catégorie qui a des sous-catégories reste au premier niveau."),
        ["categorie_nom_reserve"] = Erreur.Conflit("nom-reserve", "Ce nom est celui d'une catégorie système."),
        ["categorie_parent_introuvable"] = Erreur.Introuvable("categorie-introuvable", "Catégorie introuvable."),
        ["categorie_visee_introuvable"] = Erreur.Introuvable("categorie-introuvable", "Catégorie introuvable."),
        ["categorie_nom_unique"] = Erreur.Conflit("nom-deja-pris", "Une catégorie de même niveau porte déjà ce nom."),
    };

    // Erreur rendue quand deux demandes simultanées se gênent : le client peut simplement réessayer.
    private static readonly Erreur Concurrence = Erreur.Conflit("modification-concurrente", "Une autre modification était en cours. Réessayez.");

    // Erreur métier correspondant à une exception de la base, ou null si elle n'est pas un refus attendu.
    public static Erreur? Traduire(Exception exception)
    {
        // Ligne modifiée ou supprimée par une autre demande entre la lecture et l'écriture.
        if (exception is DbUpdateConcurrencyException)
        {
            return Concurrence;
        }

        var postgres = exception as PostgresException ?? (exception as DbUpdateException)?.InnerException as PostgresException;
        if (postgres is null)
        {
            return null;
        }

        if (postgres.ConstraintName is { } contrainte && ContraintesConnues.TryGetValue(contrainte, out var connue))
        {
            return connue;
        }

        return postgres.SqlState switch
        {
            PostgresErrorCodes.UniqueViolation => Erreur.Conflit("doublon", "Cet élément existe déjà."),
            PostgresErrorCodes.CheckViolation => Erreur.Validation("donnees-invalides", "Les données envoyées ne sont pas valides."),
            PostgresErrorCodes.ForeignKeyViolation => Erreur.Conflit("element-utilise", "Cet élément est encore utilisé."),
            PostgresErrorCodes.InsufficientPrivilege => Erreur.Interdit("acces-refuse", "Accès refusé."),
            PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure => Concurrence,
            _ => null,
        };
    }
}
