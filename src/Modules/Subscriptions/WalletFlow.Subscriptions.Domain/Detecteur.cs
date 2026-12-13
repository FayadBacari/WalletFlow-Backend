namespace WalletFlow.Subscriptions.Domain;

// Suite de paiements réguliers d'un marchand, dans une devise (RG-ABO-03).
public sealed record Detection(Periodicite Periodicite, IReadOnlyList<Debit> Paiements)
{
    // Dernier paiement de la suite.
    public Debit Dernier => Paiements[^1];
}

// Détection des abonnements parmi les débits d'un marchand dans une devise (RG-ABO-02, RG-ABO-03).
public static class Detecteur
{
    // Paiements du groupe tolérés entre le premier et le dernier paiement d'une suite (un doublon, par exemple).
    public const int IntrusTolere = 1;

    // Au plus une suite régulière par groupe de montants proches : la plus récente. Des paiements plus
    // fréquents que la périodicité (un café chaque jour, des courses deux fois par semaine) ne forment pas
    // d'abonnement, car ils s'intercalent dans la suite (RG-ABO-03).
    public static IReadOnlyList<Detection> Detecter(IEnumerable<Debit> debits) =>
        [.. Grouper(debits).Select(g => Meilleure([.. g.OrderBy(d => d.Date).ThenBy(d => d.IdPaiement)])).OfType<Detection>()];

    // Groupes de montants proches : les débits triés par montant sont coupés là où l'écart entre deux montants
    // voisins dépasse 20 % (RG-ABO-02).
    public static IReadOnlyList<IReadOnlyList<Debit>> Grouper(IEnumerable<Debit> debits)
    {
        var groupes = new List<IReadOnlyList<Debit>>();
        var courant = new List<Debit>();
        foreach (var debit in debits.Where(d => d.Montant > 0).OrderBy(d => d.Montant).ThenBy(d => d.IdPaiement))
        {
            if (courant.Count > 0 && !Periodicites.Proche(debit.Montant, courant[^1].Montant))
            {
                groupes.Add(courant);
                courant = [];
            }

            courant.Add(debit);
        }

        if (courant.Count > 0)
        {
            groupes.Add(courant);
        }

        return groupes;
    }

    // Paiements du groupe (trié par date) entre deux dates incluses qui n'appartiennent pas à la suite.
    public static int Intrus(IReadOnlyList<Debit> tries, IReadOnlyList<Debit> suite)
    {
        var debut = suite[0].Date;
        var fin = suite[^1].Date;
        return tries.Count(d => d.Date >= debut && d.Date <= fin) - suite.Count;
    }

    // Meilleure suite d'un groupe trié par date : celle qui finit le plus tard, puis la plus longue, puis la plus courte périodicité.
    private static Detection? Meilleure(IReadOnlyList<Debit> tries)
    {
        var jours = tries.Select(d => d.Date.DayNumber).ToArray();
        return Periodicites.Toutes
            .Select(p => Suite(tries, jours, p))
            .OfType<Detection>()
            .OrderByDescending(d => d.Dernier.Date)
            .ThenByDescending(d => d.Paiements.Count)
            .ThenBy(d => d.Periodicite)
            .FirstOrDefault();
    }

    // Plus longue suite de paiements à intervalle permis qui finit le plus tard. Les plus anciens sont retirés
    // tant que les montants s'écartent de plus de 20 % de la médiane (une hausse progressive sur des années) ou
    // que plus d'un autre paiement du groupe s'intercale entre le premier et le dernier.
    private static Detection? Suite(IReadOnlyList<Debit> tries, int[] jours, Periodicite periodicite)
    {
        var (min, max, requis) = Periodicites.Regle(periodicite);
        var longueur = new int[tries.Count];
        var precedent = new int[tries.Count];
        for (var i = 0; i < tries.Count; i++)
        {
            longueur[i] = 1;
            precedent[i] = -1;
            for (var j = i - 1; j >= 0; j--)
            {
                var ecart = jours[i] - jours[j];
                if (ecart > max)
                {
                    break;
                }

                if (ecart >= min && longueur[j] + 1 > longueur[i])
                {
                    longueur[i] = longueur[j] + 1;
                    precedent[i] = j;
                }
            }
        }

        for (var fin = tries.Count - 1; fin >= 0; fin--)
        {
            if (longueur[fin] < requis)
            {
                continue;
            }

            var suite = new List<Debit>();
            for (var k = fin; k >= 0; k = precedent[k])
            {
                suite.Add(tries[k]);
            }

            suite.Reverse();
            while (suite.Count >= requis && (!MontantsProches(suite) || IntrusEntre(jours, suite) > IntrusTolere))
            {
                suite.RemoveAt(0);
            }

            if (suite.Count >= requis)
            {
                return new Detection(periodicite, suite);
            }
        }

        return null;
    }

    // Intrus comptés par recherche dichotomique dans les jours triés du groupe.
    private static int IntrusEntre(int[] jours, List<Debit> suite)
    {
        var debut = PremierAuMoins(jours, suite[0].Date.DayNumber);
        var apres = PremierAuMoins(jours, suite[^1].Date.DayNumber + 1);
        return apres - debut - suite.Count;
    }

    // Position du premier jour supérieur ou égal à la valeur dans un tableau trié.
    private static int PremierAuMoins(int[] jours, int valeur)
    {
        var (bas, haut) = (0, jours.Length);
        while (bas < haut)
        {
            var milieu = bas + ((haut - bas) / 2);
            if (jours[milieu] < valeur)
            {
                bas = milieu + 1;
            }
            else
            {
                haut = milieu;
            }
        }

        return bas;
    }

    // Vrai si chaque montant reste à 20 % au plus de la médiane (RG-ABO-03).
    private static bool MontantsProches(IReadOnlyList<Debit> suite)
    {
        var montants = suite.Select(d => d.Montant).Order().ToList();
        var milieu = montants.Count / 2;
        var mediane = montants.Count % 2 == 1 ? montants[milieu] : (montants[milieu - 1] + montants[milieu]) / 2;
        return montants.All(m => Periodicites.Proche(m, mediane));
    }
}
