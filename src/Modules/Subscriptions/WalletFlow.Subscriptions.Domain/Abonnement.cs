using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Subscriptions.Domain;

// Abonnement détecté (RG-ABO-04 à RG-ABO-07, RG-ALE-04).
public sealed class Abonnement
{
    // Longueur maximale du nom (MPD).
    public const int LongueurNomMax = 100;

    private Abonnement()
    {
    }

    public Guid IdAbonnement { get; private set; }

    public IdUtilisateur IdUtilisateur { get; private set; }

    public string CleMarchand { get; private set; } = string.Empty;

    public string Nom { get; private set; } = string.Empty;

    public Periodicite Periodicite { get; private set; }

    public Devise Devise { get; private set; }

    public decimal MontantActuel { get; private set; }

    public DateOnly DernierPaiementLe { get; private set; }

    public DateOnly ProchainPaiementLe { get; private set; }

    public Decision Decision { get; private set; }

    public Activite Activite { get; private set; }

    public bool AlertesPrix { get; private set; }

    public DateTimeOffset DetecteLe { get; private set; }

    // Vrai si l'abonnement peut produire des alertes : ni ignoré (RG-ABO-05), ni terminé (RG-ABO-07).
    public bool Surveille => Decision != Decision.Ignore && Activite == Activite.Actif;

    // Nom d'un abonnement dont le marchand n'a pas de nom affichable ; jamais la clé interne du marchand
    // (« lib:… », « id:… »), illisible pour l'utilisateur, qui peut le renommer.
    public const string NomParDefaut = "Abonnement";

    // Abonnement tiré d'une suite régulière, à confirmer, nommé comme son marchand.
    public static Abonnement Detecter(
        Guid id,
        IdUtilisateur utilisateur,
        string cleMarchand,
        string nomMarchand,
        Devise devise,
        Detection detection,
        DateOnly aujourdhui,
        DateTimeOffset maintenant)
    {
        var abonnement = new Abonnement
        {
            IdAbonnement = id,
            IdUtilisateur = utilisateur,
            CleMarchand = cleMarchand,
            Nom = NormaliserNom(nomMarchand) ?? NomParDefaut,
            Periodicite = detection.Periodicite,
            Devise = devise,
            Decision = Decision.AConfirmer,
            AlertesPrix = true,
            DetecteLe = maintenant,
        };
        abonnement.Recalculer(detection.Paiements, aujourdhui);
        return abonnement;
    }

    // Vrai si le débit tombe dans l'intervalle attendu après le dernier paiement (RG-ABO-06).
    public bool DansIntervalle(DateOnly date)
    {
        var (min, max, _) = Periodicites.Regle(Periodicite);
        var ecart = date.DayNumber - DernierPaiementLe.DayNumber;
        return ecart >= min && ecart <= max;
    }

    // Vrai si le débit se rattache à l'abonnement : dans l'intervalle attendu quel que soit son montant,
    // ou hors de l'intervalle avec un montant proche du montant actuel (RG-ABO-06).
    public bool Accepte(Debit debit) => DansIntervalle(debit.Date) || Periodicites.Proche(debit.Montant, MontantActuel);

    // Rattache un débit : s'il est le plus récent, il devient le montant actuel et le dernier paiement, et
    // l'abonnement redevient actif.
    public void Rattacher(Debit debit, DateOnly aujourdhui)
    {
        if (debit.Date >= DernierPaiementLe)
        {
            MontantActuel = debit.Montant;
            DernierPaiementLe = debit.Date;
            ProchainPaiementLe = Periodicites.Ajouter(debit.Date, Periodicite);
        }

        MettreAJourActivite(aujourdhui);
    }

    // Recalcule montant actuel, dates et activité à partir des prélèvements (après une suppression).
    public void Recalculer(IReadOnlyCollection<Debit> prelevements, DateOnly aujourdhui)
    {
        var dernier = prelevements.OrderBy(p => p.Date).ThenBy(p => p.IdPaiement).Last();
        MontantActuel = dernier.Montant;
        DernierPaiementLe = dernier.Date;
        ProchainPaiementLe = Periodicites.Ajouter(dernier.Date, Periodicite);
        MettreAJourActivite(aujourdhui);
    }

    // Terminé sans paiement depuis plus de deux périodes, actif sinon (RG-ABO-07). Vrai si l'activité a changé.
    public bool MettreAJourActivite(DateOnly aujourdhui)
    {
        var activite = aujourdhui > Periodicites.Ajouter(DernierPaiementLe, Periodicite, 2) ? Activite.Termine : Activite.Actif;
        var change = activite != Activite;
        Activite = activite;
        return change;
    }

    // Modifications de l'utilisateur : nom, décision et alertes de hausse de prix (RG-ABO-04, RG-ABO-05, RG-ALE-04).
    public void Modifier(string nom, Decision decision, bool alertesPrix)
    {
        Nom = NormaliserNom(nom) ?? throw new ArgumentException("Nom invalide.", nameof(nom));
        Decision = decision;
        AlertesPrix = alertesPrix;
    }

    // Nom propre : espaces réduits, 100 caractères au plus ; null s'il est vide ou contient un caractère de contrôle.
    public static string? NormaliserNom(string? nom)
    {
        if (nom is null)
        {
            return null;
        }

        var propre = string.Join(' ', nom.Normalize(System.Text.NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (propre.Any(char.IsControl) || propre.Length == 0)
        {
            return null;
        }

        return Textes.Couper(propre, LongueurNomMax).TrimEnd();
    }
}

// Prélèvement rattaché à un abonnement, dans la devise de l'abonnement (RG-ABO-04).
public sealed class Prelevement
{
    private Prelevement()
    {
    }

    public Guid IdPaiement { get; private set; }

    public Guid IdAbonnement { get; private set; }

    public IdUtilisateur IdUtilisateur { get; private set; }

    public DateOnly DateOperation { get; private set; }

    public decimal Montant { get; private set; }

    // Débit correspondant.
    public Debit EnDebit() => new(IdPaiement, DateOperation, Montant);

    // Prélèvement d'un débit.
    public static Prelevement Rattacher(Abonnement abonnement, Debit debit) => new()
    {
        IdPaiement = debit.IdPaiement,
        IdAbonnement = abonnement.IdAbonnement,
        IdUtilisateur = abonnement.IdUtilisateur,
        DateOperation = debit.Date,
        Montant = debit.Montant,
    };
}

// Alerte d'abonnement à produire (RG-ALE-01, RG-ALE-02).
public sealed record Anomalie(bool EstDoublon, Debit Precedent, Debit Nouveau);

// Surveillance des débits rattachés (RG-ALE-01 à RG-ALE-04).
public static class Surveillance
{
    // Hausse minimale, en part du montant précédent et en valeur.
    public const decimal HausseMinPart = 0.03m;
    public const decimal HausseMinValeur = 0.50m;

    // Âge maximal, en jours, d'un débit qui déclenche une alerte (RG-ALE-03).
    public const int AgeMaxJours = 30;

    // Doublon (le débit le plus proche à moins d'une demi-période), sinon hausse par rapport au précédent ;
    // null sinon. Les débits datés de plus de 30 jours n'en produisent pas.
    public static Anomalie? Examiner(Abonnement abonnement, Debit nouveau, IReadOnlyCollection<Debit> autres, DateOnly aujourdhui)
    {
        if (nouveau.Date.DayNumber <= aujourdhui.DayNumber - AgeMaxJours)
        {
            return null;
        }

        var proche = autres
            .Where(a => a.IdPaiement != nouveau.IdPaiement && Math.Abs(a.Date.DayNumber - nouveau.Date.DayNumber) < Periodicites.DemiPeriode(abonnement.Periodicite))
            .OrderBy(a => Math.Abs(a.Date.DayNumber - nouveau.Date.DayNumber))
            .ThenBy(a => a.IdPaiement)
            .FirstOrDefault();
        if (proche is not null)
        {
            return proche.Date <= nouveau.Date ? new Anomalie(true, proche, nouveau) : new Anomalie(true, nouveau, proche);
        }

        var precedent = autres
            .Where(a => a.IdPaiement != nouveau.IdPaiement && a.Date < nouveau.Date)
            .OrderByDescending(a => a.Date)
            .ThenByDescending(a => a.IdPaiement)
            .FirstOrDefault();
        return abonnement.AlertesPrix
            && precedent is not null
            && nouveau.Montant >= precedent.Montant * (1 + HausseMinPart)
            && nouveau.Montant - precedent.Montant >= HausseMinValeur
                ? new Anomalie(false, precedent, nouveau)
                : null;
    }

    // Historique des montants : le premier prélèvement puis chaque changement de montant (RG-ABO-04).
    public static IReadOnlyList<Debit> Historique(IEnumerable<Debit> prelevements)
    {
        var historique = new List<Debit>();
        foreach (var p in prelevements.OrderBy(p => p.Date).ThenBy(p => p.IdPaiement))
        {
            if (historique.Count == 0 || historique[^1].Montant != p.Montant)
            {
                historique.Add(p);
            }
        }

        return historique;
    }
}
