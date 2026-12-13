namespace WalletFlow.Subscriptions.Domain;

// Périodicité d'un abonnement (RG-ABO-03).
public enum Periodicite
{
    Hebdomadaire,
    Mensuelle,
    Trimestrielle,
    Annuelle,
}

// Décision de l'utilisateur sur un abonnement détecté (RG-ABO-05).
public enum Decision
{
    AConfirmer,
    Confirme,
    Ignore,
}

// Activité d'un abonnement (RG-ABO-07).
public enum Activite
{
    Actif,
    Termine,
}

// Débit d'un marchand, dans la devise de l'abonnement, montant positif.
public sealed record Debit(Guid IdPaiement, DateOnly Date, decimal Montant);

// Intervalles, nombres de paiements et durées de chaque périodicité (RG-ABO-03, RG-ABO-07, RG-ALE-01).
public static class Periodicites
{
    // Écart de montant toléré (RG-ABO-02, RG-ABO-03, RG-ABO-06).
    public const decimal EcartMontant = 0.20m;

    public static IReadOnlyList<Periodicite> Toutes { get; } = [Periodicite.Hebdomadaire, Periodicite.Mensuelle, Periodicite.Trimestrielle, Periodicite.Annuelle];

    // Intervalle permis entre deux paiements, en jours, et nombre de paiements nécessaires à la détection.
    public static (int Min, int Max, int Requis) Regle(Periodicite periodicite) => periodicite switch
    {
        Periodicite.Hebdomadaire => (6, 8, 3),
        Periodicite.Mensuelle => (27, 34, 3),
        Periodicite.Trimestrielle => (85, 97, 2),
        _ => (358, 372, 2),
    };

    // Date décalée d'un nombre de périodes.
    public static DateOnly Ajouter(DateOnly date, Periodicite periodicite, int fois = 1) => periodicite switch
    {
        Periodicite.Hebdomadaire => date.AddDays(7 * fois),
        Periodicite.Mensuelle => date.AddMonths(fois),
        Periodicite.Trimestrielle => date.AddMonths(3 * fois),
        _ => date.AddYears(fois),
    };

    // Moitié de la périodicité, en jours : deux débits plus proches sont un prélèvement en double (RG-ALE-01).
    public static decimal DemiPeriode(Periodicite periodicite) => periodicite switch
    {
        Periodicite.Hebdomadaire => 3.5m,
        Periodicite.Mensuelle => 15m,
        Periodicite.Trimestrielle => 45.5m,
        _ => 182.5m,
    };

    // Vrai si le montant est proche de la référence (écart de 20 % au plus).
    public static bool Proche(decimal montant, decimal reference) => Math.Abs(montant - reference) <= reference * EcartMontant;
}
