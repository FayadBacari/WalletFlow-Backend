using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Ledger.Domain;

// Ce qui reconnaît le paiement comptabilisé qui remplace une attente : compte, devise, montant, date, date d'import
// et marchand.
public sealed record TraceAttente(Guid IdCompte, Devise Devise, decimal Montant, DateOnly DateOperation, DateTimeOffset ImporteLe, string? CleMarchand);

// Suivi des paiements en attente (RG-SYN-06) : quand un paiement en attente disparaît de la banque sous son
// identifiant, il est soit annulé, soit remplacé par le paiement comptabilisé correspondant, dont l'identifiant
// diffère souvent. Le remplaçant est un paiement comptabilisé du même compte, importé après lui, de même devise
// et de même sens, de montant proche et de date voisine ; le même marchand est préféré.
public static class SuiviAttentes
{
    // Écart de montant toléré entre l'attente et le paiement comptabilisé (pourboire, change, hôtel).
    public const decimal EcartMontant = 0.20m;

    // Le paiement comptabilisé peut être daté jusqu'à 3 jours avant et 10 jours après l'attente.
    public const int JoursAvant = 3;
    public const int JoursApres = 10;

    // Paiement comptabilisé qui remplace l'attente, ou null si elle a été annulée.
    public static Paiement? Remplacant(Paiement attente, IEnumerable<Paiement> comptabilises, IReadOnlySet<Guid> dejaPris) =>
        Remplacant(attente.Trace(), comptabilises, dejaPris);

    // Paiement comptabilisé qui remplace l'attente décrite par sa trace, ou null.
    public static Paiement? Remplacant(TraceAttente attente, IEnumerable<Paiement> comptabilises, IReadOnlySet<Guid> dejaPris)
    {
        var tolerance = Math.Max(Math.Abs(attente.Montant) * EcartMontant, 1m);
        return comptabilises
            .Where(c => !dejaPris.Contains(c.IdPaiement)
                && c.Statut == StatutPaiement.Comptabilise
                && c.IdCompte == attente.IdCompte
                && c.Devise == attente.Devise
                && Math.Sign(c.Montant) == Math.Sign(attente.Montant)
                && Math.Abs(c.Montant - attente.Montant) <= tolerance
                && c.DateOperation >= attente.DateOperation.AddDays(-JoursAvant)
                && c.DateOperation <= attente.DateOperation.AddDays(JoursApres)
                && c.ImporteLe >= attente.ImporteLe)
            .OrderBy(c => string.Equals(c.CleMarchand, attente.CleMarchand, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(c => Math.Abs(c.Montant - attente.Montant))
            .ThenBy(c => Math.Abs(c.DateOperation.DayNumber - attente.DateOperation.DayNumber))
            .ThenBy(c => c.IdPaiement)
            .FirstOrDefault();
    }
}

// Choix de catégorie fait sur un paiement en attente qui a disparu de la banque avant que son paiement comptabilisé
// arrive (synchronisation suivante, ou paquet repris après un autre) : il est gardé 30 jours pour être reporté sur
// le paiement comptabilisé qui le remplace (RG-SYN-06).
public sealed class ChoixAttente
{
    // Durée de garde : bien au-delà des 10 jours qui séparent au plus l'attente de son paiement comptabilisé.
    public const int JoursDeGarde = 30;

    private ChoixAttente()
    {
    }

    public Guid IdChoix { get; private set; }

    public Guid IdCompte { get; private set; }

    public IdUtilisateur IdUtilisateur { get; private set; }

    public Guid IdCategorie { get; private set; }

    public DateOnly DateOperation { get; private set; }

    public decimal Montant { get; private set; }

    public Devise Devise { get; private set; }

    public string? CleMarchand { get; private set; }

    public DateTimeOffset ImporteLe { get; private set; }

    public DateTimeOffset CreeLe { get; private set; }

    // Garde le choix fait sur l'attente disparue ; une attente sans choix manuel n'a rien à garder.
    public static ChoixAttente Garder(Guid id, Paiement attente, DateTimeOffset maintenant)
    {
        if (!attente.ChoixManuel || attente.Statut != StatutPaiement.EnAttente)
        {
            throw new ArgumentException("Seul le choix manuel d'un paiement en attente est gardé.", nameof(attente));
        }

        return new ChoixAttente
        {
            IdChoix = id,
            IdCompte = attente.IdCompte,
            IdUtilisateur = attente.IdUtilisateur,
            IdCategorie = attente.IdCategorie,
            DateOperation = attente.DateOperation,
            Montant = attente.Montant,
            Devise = attente.Devise,
            CleMarchand = attente.CleMarchand,
            ImporteLe = attente.ImporteLe,
            CreeLe = maintenant,
        };
    }

    // Ce qui sert à reconnaître le paiement comptabilisé qui remplace l'attente.
    public TraceAttente Trace() => new(IdCompte, Devise, Montant, DateOperation, ImporteLe, CleMarchand);
}
