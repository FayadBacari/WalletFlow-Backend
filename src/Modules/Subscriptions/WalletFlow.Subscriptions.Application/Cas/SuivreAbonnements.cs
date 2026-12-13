using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Ledger.Contracts;
using WalletFlow.Subscriptions.Application.Ports;
using WalletFlow.Subscriptions.Contracts;
using WalletFlow.Subscriptions.Domain;

namespace WalletFlow.Subscriptions.Application.Cas;

// Nouveaux débits : rattachement aux abonnements connus avec leurs alertes (RG-ABO-06, RG-ALE-01 à RG-ALE-04),
// puis détection de nouveaux abonnements parmi les débits libres des mêmes marchands (RG-ABO-01 à RG-ABO-03).
public sealed class SuivreAbonnements(
    IDepotSubscriptions depot,
    IUniteDeTravailSubscriptions unite,
    IHistoriqueDebits historique,
    IUtilisateurCourant utilisateur,
    TimeProvider horloge)
{
    // Profondeur de l'historique relu pour la détection (celle de l'historique bancaire, RG-CNX-04, plus une marge).
    private const int MoisHistorique = 25;

    // Traite les débits d'un paquet.
    public async Task ExecuterAsync(PaiementsEnregistres message, CancellationToken annulation)
    {
        var debits = message.Debits.Where(d => d.Montant > 0 && Devise.TryDepuis(d.Devise, out _)).ToList();
        if (debits.Count == 0)
        {
            return;
        }

        await depot.VerrouillerAsync(annulation);
        var maintenant = horloge.GetUtcNow();
        var aujourdhui = DatesParis.Jour(maintenant);
        var cles = debits.Select(d => d.CleMarchand).Distinct(StringComparer.Ordinal).ToList();
        var abonnements = (await depot.LireParMarchandsAsync(cles, annulation)).ToList();
        var prelevements = (await depot.LirePrelevementsAsync(abonnements.Select(a => a.IdAbonnement).ToList(), annulation))
            .GroupBy(p => p.IdAbonnement)
            .ToDictionary(g => g.Key, g => g.Select(p => p.EnDebit()).ToList());
        var rattaches = (await depot.LirePrelevementsDesPaiementsAsync(debits.Select(d => d.IdPaiement).ToList(), annulation))
            .Select(p => p.IdPaiement)
            .ToHashSet();

        foreach (var debit in debits.Where(d => !rattaches.Contains(d.IdPaiement)).OrderBy(d => d.DateOperation).ThenBy(d => d.IdPaiement))
        {
            if (await RattacherAsync(debit, abonnements, prelevements, message.PremierImport, aujourdhui))
            {
                rattaches.Add(debit.IdPaiement);
            }
        }

        await DetecterAsync(cles, rattaches, abonnements, maintenant, aujourdhui, annulation);
        await unite.ValiderAsync(annulation);
    }

    // Rattache le débit à l'abonnement qui l'accepte et dont le montant est le plus proche ; publie l'alerte
    // éventuelle. Vrai s'il est rattaché.
    private async Task<bool> RattacherAsync(
        DebitEnregistre enregistre,
        IReadOnlyList<Abonnement> abonnements,
        Dictionary<Guid, List<Debit>> prelevements,
        bool premierImport,
        DateOnly aujourdhui)
    {
        var debit = new Debit(enregistre.IdPaiement, enregistre.DateOperation, enregistre.Montant);
        var cible = abonnements
            .Where(a => string.Equals(a.CleMarchand, enregistre.CleMarchand, StringComparison.Ordinal)
                && string.Equals(a.Devise.Code, enregistre.Devise, StringComparison.Ordinal)
                && a.Accepte(debit))
            .OrderBy(a => Math.Abs(a.MontantActuel - debit.Montant))
            .ThenBy(a => a.DansIntervalle(debit.Date) ? 0 : 1)
            .ThenBy(a => a.IdAbonnement)
            .FirstOrDefault();
        if (cible is null)
        {
            return false;
        }

        if (!prelevements.TryGetValue(cible.IdAbonnement, out var autres))
        {
            autres = [];
            prelevements[cible.IdAbonnement] = autres;
        }

        if (cible.Surveille && !premierImport && Surveillance.Examiner(cible, debit, autres, aujourdhui) is { } anomalie)
        {
            await PublierAsync(cible, anomalie);
        }

        autres.Add(debit);
        depot.Ajouter(Prelevement.Rattacher(cible, debit));
        cible.Rattacher(debit, aujourdhui);
        return true;
    }

    // Détecte les abonnements parmi les débits des marchands qui ne sont rattachés à aucun abonnement, ni en base
    // ni dans ce traitement (rattaches, pas encore enregistrés).
    private async Task DetecterAsync(
        IReadOnlyList<string> cles,
        HashSet<Guid> rattaches,
        List<Abonnement> abonnements,
        DateTimeOffset maintenant,
        DateOnly aujourdhui,
        CancellationToken annulation)
    {
        var connus = await historique.LireAsync(cles, aujourdhui.AddMonths(-MoisHistorique), annulation);
        var pris = (await depot.LirePrelevementsDesPaiementsAsync(connus.Select(d => d.IdPaiement).ToList(), annulation))
            .Select(p => p.IdPaiement)
            .Concat(rattaches)
            .ToHashSet();
        var parPaiement = connus.ToDictionary(d => d.IdPaiement);
        foreach (var groupe in connus.Where(d => !pris.Contains(d.IdPaiement)).GroupBy(d => (d.CleMarchand, d.Devise)))
        {
            if (!Devise.TryDepuis(groupe.Key.Devise, out var devise))
            {
                continue;
            }

            foreach (var detection in Detecteur.Detecter(groupe.Select(d => new Debit(d.IdPaiement, d.DateOperation, d.Montant))))
            {
                var nom = parPaiement[detection.Dernier.IdPaiement].NomMarchand;
                var abonnement = Abonnement.Detecter(Identifiants.Nouveau(horloge), utilisateur.Id, groupe.Key.CleMarchand, nom, devise, detection, aujourdhui, maintenant);
                depot.Ajouter(abonnement);
                abonnements.Add(abonnement);
                foreach (var paiement in detection.Paiements)
                {
                    depot.Ajouter(Prelevement.Rattacher(abonnement, paiement));
                }
            }
        }
    }

    // Publie l'alerte de doublon ou de hausse de prix.
    private async Task PublierAsync(Abonnement abonnement, Anomalie anomalie)
    {
        var idUtilisateur = utilisateur.Id.Valeur;
        if (anomalie.EstDoublon)
        {
            await unite.PublierAsync(new DoublonDetecte(
                idUtilisateur,
                abonnement.IdAbonnement,
                abonnement.Nom,
                anomalie.Precedent.IdPaiement,
                anomalie.Precedent.Date,
                anomalie.Precedent.Montant,
                anomalie.Nouveau.IdPaiement,
                anomalie.Nouveau.Date,
                anomalie.Nouveau.Montant,
                abonnement.Devise.Code));
        }
        else
        {
            await unite.PublierAsync(new HausseDePrixDetectee(
                idUtilisateur,
                abonnement.IdAbonnement,
                abonnement.Nom,
                anomalie.Precedent.Montant,
                anomalie.Nouveau.IdPaiement,
                anomalie.Nouveau.Date,
                anomalie.Nouveau.Montant,
                abonnement.Devise.Code));
        }
    }
}

// Paiements supprimés (connexion supprimée) : leurs prélèvements partent ; un abonnement sans prélèvement
// est supprimé, les autres sont recalculés.
public sealed class OublierPaiements(IDepotSubscriptions depot, IUniteDeTravailSubscriptions unite, IUtilisateurCourant utilisateur, TimeProvider horloge)
{
    // Retire les prélèvements des paiements supprimés.
    public async Task ExecuterAsync(PaiementsSupprimes message, CancellationToken annulation)
    {
        await depot.VerrouillerAsync(annulation);
        var supprimes = await depot.LirePrelevementsDesPaiementsAsync(message.IdPaiements, annulation);
        if (supprimes.Count == 0)
        {
            return;
        }

        var ids = supprimes.Select(p => p.IdPaiement).ToHashSet();
        var concernes = supprimes.Select(p => p.IdAbonnement).Distinct().ToList();
        var restants = (await depot.LirePrelevementsAsync(concernes, annulation))
            .Where(p => !ids.Contains(p.IdPaiement))
            .GroupBy(p => p.IdAbonnement)
            .ToDictionary(g => g.Key, g => g.Select(p => p.EnDebit()).ToList());
        var aujourdhui = DatesParis.Jour(horloge.GetUtcNow());
        var disparus = new List<Guid>();
        foreach (var abonnement in (await depot.LireTousAsync(annulation)).Where(a => concernes.Contains(a.IdAbonnement)))
        {
            if (restants.TryGetValue(abonnement.IdAbonnement, out var reste))
            {
                abonnement.Recalculer(reste, aujourdhui);
            }
            else
            {
                depot.Supprimer(abonnement);
                disparus.Add(abonnement.IdAbonnement);
            }
        }

        foreach (var prelevement in supprimes.Where(p => !disparus.Contains(p.IdAbonnement)))
        {
            depot.Supprimer(prelevement);
        }

        if (disparus.Count > 0)
        {
            await unite.PublierAsync(new AbonnementsSupprimes(utilisateur.Id.Valeur, disparus));
        }

        await unite.ValiderAsync(annulation);
    }
}

// Activité des abonnements de l'utilisateur, recalculée chaque jour (RG-ABO-07).
public sealed class ActualiserActivite(IDepotSubscriptions depot, IUniteDeTravailSubscriptions unite, TimeProvider horloge)
{
    // Passe en « terminé » les abonnements sans paiement depuis plus de deux périodes.
    public async Task ExecuterAsync(CancellationToken annulation)
    {
        await depot.VerrouillerAsync(annulation);
        var aujourdhui = DatesParis.Jour(horloge.GetUtcNow());
        var changes = 0;
        foreach (var abonnement in await depot.LireTousAsync(annulation))
        {
            changes += abonnement.MettreAJourActivite(aujourdhui) ? 1 : 0;
        }

        if (changes > 0)
        {
            await unite.ValiderAsync(annulation);
        }
    }
}
