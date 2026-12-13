using Microsoft.EntityFrameworkCore;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Ledger.Application.Cas;
using WalletFlow.Ledger.Application.Ports;
using WalletFlow.Ledger.Contracts;
using WalletFlow.Ledger.Domain;
using Wolverine.EntityFrameworkCore;

namespace WalletFlow.Ledger.Infrastructure.Persistance;

// Transaction du module Ledger.
public sealed class UniteDeTravailLedger(LedgerDbContext contexte, IDbContextOutbox<LedgerDbContext> outbox, IUtilisateurCourant utilisateur)
    : UniteDeTravail<LedgerDbContext>(contexte, outbox, utilisateur), IUniteDeTravailLedger;

// Données Ledger de l'utilisateur courant (filtres globaux + RLS).
public sealed class DepotLedger(UniteDeTravailLedger unite, IUtilisateurCourant utilisateur) : IDepotLedger
{
    // Catégories système et de l'utilisateur.
    public async Task<IReadOnlyList<Categorie>> LireCategoriesAsync(CancellationToken annulation) =>
        await (await Contexte(annulation)).Categories.ToListAsync(annulation);

    // Catégorie visible.
    public async Task<Categorie?> LireCategorieAsync(Guid idCategorie, CancellationToken annulation) =>
        await (await Contexte(annulation)).Categories.SingleOrDefaultAsync(c => c.IdCategorie == idCategorie, annulation);

    // Catégories système par code.
    public async Task<IReadOnlyDictionary<string, Guid>> LireCategoriesSystemeAsync(CancellationToken annulation) =>
        await (await Contexte(annulation)).Categories
            .Where(c => c.CodeSysteme != null)
            .ToDictionaryAsync(c => c.CodeSysteme!, c => c.IdCategorie, StringComparer.Ordinal, annulation);

    // Nom déjà pris au même niveau ; la colonne compare sans majuscules ni accents (collation du MPD).
    public async Task<bool> NomPrisAsync(string nom, Guid? idParent, Guid? sauf, CancellationToken annulation) =>
        await (await Contexte(annulation)).Categories
            .AnyAsync(c => c.IdUtilisateur != null && c.IdParent == idParent && c.Nom == nom && c.IdCategorie != sauf, annulation);

    // Vrai si une catégorie système porte ce nom ; la colonne compare avec la collation ledger.insensible.
    public async Task<bool> NomSystemeAsync(string nom, CancellationToken annulation) =>
        await (await Contexte(annulation)).Categories.AnyAsync(c => c.IdUtilisateur == null && c.Nom == nom, annulation);

    // Vrai si la catégorie a des sous-catégories.
    public async Task<bool> ASousCategoriesAsync(Guid idCategorie, CancellationToken annulation) =>
        await (await Contexte(annulation)).Categories.AnyAsync(c => c.IdParent == idCategorie, annulation);

    // Ajoute une catégorie.
    public void AjouterCategorie(Categorie categorie) => unite.Contexte.Categories.Add(categorie);

    // Supprime une catégorie.
    public void SupprimerCategorie(Categorie categorie) => unite.Contexte.Categories.Remove(categorie);

    // Paiements, règles et choix gardés passent dans la catégorie de remplacement. Une catégorie de l'utilisateur ne
    // contient que des choix et des paiements de règle : l'origine « défaut » reste réservée aux catégories système,
    // ce que vérifie le déclencheur du MPD.
    public async Task RemplacerCategorieAsync(Guid ancienne, Guid nouvelle, DateTimeOffset maintenant, CancellationToken annulation)
    {
        var contexte = await Contexte(annulation);
        await contexte.Paiements.Where(p => p.IdCategorie == ancienne)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IdCategorie, nouvelle).SetProperty(p => p.ModifieLe, maintenant), annulation);
        await contexte.Regles.Where(r => r.IdCategorie == ancienne)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.IdCategorie, nouvelle), annulation);
        await contexte.ChoixAttente.Where(c => c.IdCategorie == ancienne)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IdCategorie, nouvelle), annulation);
    }

    // Paiement de l'utilisateur.
    public async Task<Paiement?> LirePaiementAsync(Guid idPaiement, CancellationToken annulation) =>
        await (await Contexte(annulation)).Paiements.SingleOrDefaultAsync(p => p.IdPaiement == idPaiement, annulation);

    // Paiements connus d'un compte parmi les identifiants donnés.
    public async Task<IReadOnlyList<Paiement>> LirePaiementsAsync(Guid idCompte, IReadOnlyCollection<string> identifiants, CancellationToken annulation) =>
        identifiants.Count == 0
            ? []
            : await (await Contexte(annulation)).Paiements
                .Where(p => p.IdCompte == idCompte && identifiants.Contains(p.IdentifiantFournisseur))
                .ToListAsync(annulation);

    // Attentes d'un compte.
    public async Task<IReadOnlyList<Paiement>> LireEnAttenteAsync(Guid idCompte, CancellationToken annulation) =>
        await (await Contexte(annulation)).Paiements
            .Where(p => p.IdCompte == idCompte && p.Statut == StatutPaiement.EnAttente)
            .ToListAsync(annulation);

    // Paiements comptabilisés importés depuis la date donnée.
    public async Task<IReadOnlyList<Paiement>> LireComptabilisesImportesDepuisAsync(Guid idCompte, DateTimeOffset depuis, CancellationToken annulation) =>
        await (await Contexte(annulation)).Paiements
            .Where(p => p.IdCompte == idCompte && p.Statut == StatutPaiement.Comptabilise && p.ImporteLe >= depuis)
            .ToListAsync(annulation);

    // Paiements classés par la règle d'un marchand.
    public async Task<IReadOnlyList<Paiement>> LirePaiementsDeRegleAsync(string cleMarchand, CancellationToken annulation) =>
        await (await Contexte(annulation)).Paiements
            .Where(p => p.CleMarchand == cleMarchand && p.SourceCategorie == SourceCategorie.Regle)
            .ToListAsync(annulation);

    // Applique la règle à tous les paiements du marchand qui ne sont pas un choix de l'utilisateur.
    public async Task AppliquerRegleAsync(string cleMarchand, Guid idCategorie, DateTimeOffset maintenant, CancellationToken annulation) =>
        await (await Contexte(annulation)).Paiements
            .Where(p => p.CleMarchand == cleMarchand && p.SourceCategorie != SourceCategorie.Manuelle)
            .ExecuteUpdateAsync(
                s => s.SetProperty(p => p.IdCategorie, idCategorie)
                    .SetProperty(p => p.SourceCategorie, SourceCategorie.Regle)
                    .SetProperty(p => p.ModifieLe, maintenant),
                annulation);

    // Ajoute un paiement.
    public void AjouterPaiement(Paiement paiement) => unite.Contexte.Paiements.Add(paiement);

    // Supprime un paiement.
    public void SupprimerPaiement(Paiement paiement) => unite.Contexte.Paiements.Remove(paiement);

    // Choix gardés d'un compte.
    public async Task<IReadOnlyList<ChoixAttente>> LireChoixAttenteAsync(Guid idCompte, CancellationToken annulation) =>
        await (await Contexte(annulation)).ChoixAttente
            .Where(c => c.IdCompte == idCompte)
            .OrderBy(c => c.DateOperation)
            .ThenBy(c => c.IdChoix)
            .ToListAsync(annulation);

    // Garde un choix.
    public void AjouterChoixAttente(ChoixAttente choix) => unite.Contexte.ChoixAttente.Add(choix);

    // Retire un choix gardé.
    public void SupprimerChoixAttente(ChoixAttente choix) => unite.Contexte.ChoixAttente.Remove(choix);

    // Supprime les paiements et les choix gardés des comptes, et renvoie les comptabilisés supprimés.
    public async Task<IReadOnlyList<Guid>> SupprimerPaiementsDesComptesAsync(IReadOnlyCollection<Guid> idComptes, CancellationToken annulation)
    {
        var contexte = await Contexte(annulation);
        await contexte.ChoixAttente.Where(c => idComptes.Contains(c.IdCompte)).ExecuteDeleteAsync(annulation);
        var comptabilises = await contexte.Paiements
            .Where(p => idComptes.Contains(p.IdCompte) && p.Statut == StatutPaiement.Comptabilise)
            .Select(p => p.IdPaiement)
            .ToListAsync(annulation);
        await contexte.Paiements.Where(p => idComptes.Contains(p.IdCompte)).ExecuteDeleteAsync(annulation);
        return comptabilises;
    }

    // Verrou consultatif de transaction sur les catégories de l'utilisateur, de même clé que celui du déclencheur.
    public async Task VerrouillerCategoriesAsync(CancellationToken annulation)
    {
        var cle = "ledger.categorie:" + utilisateur.Id.Valeur.ToString("D");
        await (await Contexte(annulation)).Database
            .ExecuteSqlAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({cle}, 0))", annulation);
    }

    // Verrou consultatif de transaction par compte, attendu s'il est pris.
    public async Task VerrouillerCompteAsync(Guid idCompte, CancellationToken annulation)
    {
        var cle = "ledger.compte:" + idCompte.ToString("D");
        await (await Contexte(annulation)).Database
            .ExecuteSqlAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({cle}, 0))", annulation);
    }

    // Verrou consultatif de transaction sur le classement de l'utilisateur, partagé ou exclusif.
    public async Task VerrouillerClassementAsync(bool exclusif, CancellationToken annulation)
    {
        var cle = "ledger.classement:" + utilisateur.Id.Valeur.ToString("D");
        var contexte = await Contexte(annulation);
        if (exclusif)
        {
            await contexte.Database.ExecuteSqlAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({cle}, 0))", annulation);
        }
        else
        {
            await contexte.Database.ExecuteSqlAsync($"SELECT pg_catalog.pg_advisory_xact_lock_shared(pg_catalog.hashtextextended({cle}, 0))", annulation);
        }
    }

    // Règles.
    public async Task<IReadOnlyList<RegleClassement>> LireReglesAsync(CancellationToken annulation) =>
        await (await Contexte(annulation)).Regles.ToListAsync(annulation);

    // Règle par identifiant.
    public async Task<RegleClassement?> LireRegleAsync(Guid idRegle, CancellationToken annulation) =>
        await (await Contexte(annulation)).Regles.SingleOrDefaultAsync(r => r.IdRegle == idRegle, annulation);

    // Règle d'un marchand.
    public async Task<RegleClassement?> LireRegleParMarchandAsync(string cleMarchand, CancellationToken annulation) =>
        await (await Contexte(annulation)).Regles.SingleOrDefaultAsync(r => r.CleMarchand == cleMarchand, annulation);

    // Met à jour la règle du marchand, sinon la crée ; ON CONFLICT couvre une création simultanée. La mise à
    // jour passe d'abord : à 500 règles, le déclencheur de limite refuserait aussi un INSERT … ON CONFLICT.
    // Le nom du marchand suit le dernier paiement choisi.
    public async Task DefinirRegleAsync(Guid idRegle, Marchand marchand, Guid idCategorie, DateTimeOffset maintenant, CancellationToken annulation)
    {
        var contexte = await Contexte(annulation);
        var cle = marchand.Cle;
        var nom = marchand.Nom;
        var modifiees = await contexte.Regles.Where(r => r.CleMarchand == cle)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.IdCategorie, idCategorie).SetProperty(r => r.NomMarchand, nom), annulation);
        if (modifiees == 0)
        {
            var idUtilisateur = utilisateur.Id.Valeur;
            await contexte.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO ledger.regle_classement (id_regle, id_utilisateur, id_categorie, cle_marchand, nom_marchand, cree_le)
                VALUES ({idRegle}, {idUtilisateur}, {idCategorie}, {cle}, {nom}, {maintenant})
                ON CONFLICT (id_utilisateur, cle_marchand) DO UPDATE SET id_categorie = EXCLUDED.id_categorie, nom_marchand = EXCLUDED.nom_marchand
                """,
                annulation);
        }
    }

    // Supprime une règle.
    public void SupprimerRegle(RegleClassement regle) => unite.Contexte.Regles.Remove(regle);

    // Supprime paiements, choix gardés, règles et catégories de l'utilisateur ; une seule instruction pour les
    // catégories, dont les clés étrangères parent-enfant ne sont vérifiées qu'à sa fin.
    public async Task SupprimerToutAsync(CancellationToken annulation)
    {
        var contexte = await Contexte(annulation);
        await contexte.Paiements.ExecuteDeleteAsync(annulation);
        await contexte.ChoixAttente.ExecuteDeleteAsync(annulation);
        await contexte.Regles.ExecuteDeleteAsync(annulation);
        await contexte.Categories.Where(c => c.IdUtilisateur != null).ExecuteDeleteAsync(annulation);
    }

    // Contexte dans la transaction de l'utilisateur courant.
    private ValueTask<LedgerDbContext> Contexte(CancellationToken annulation) => unite.ContexteAsync(annulation);
}

// Requêtes de lecture (sans suivi) du graphique, des listes et de l'export.
public sealed class RequetesLedger(UniteDeTravailLedger unite) : IRequetesLedger, IHistoriqueDebits
{
    // Sommes par catégorie sur la période.
    public async Task<IReadOnlyList<SommeCategorie>> SommesParCategorieAsync(CriteresStatistiques criteres, CancellationToken annulation) =>
        await Filtrer(await Paiements(annulation), criteres)
            .GroupBy(p => p.IdCategorie)
            .Select(g => new SommeCategorie(
                g.Key,
                g.Sum(p => p.Montant < 0 ? -p.Montant : 0m),
                g.Sum(p => p.Montant > 0 ? p.Montant : 0m),
                g.Count(),
                g.Count(p => p.Statut == StatutPaiement.EnAttente)))
            .ToListAsync(annulation);

    // Sommes par mois des catégories données.
    public async Task<IReadOnlyList<SommeMois>> SommesParMoisAsync(CriteresStatistiques criteres, IReadOnlyCollection<Guid> categories, CancellationToken annulation) =>
        await Filtrer(await Paiements(annulation), criteres)
            .Where(p => categories.Contains(p.IdCategorie))
            .GroupBy(p => new { p.DateOperation.Year, p.DateOperation.Month })
            .Select(g => new SommeMois(
                g.Key.Year,
                g.Key.Month,
                g.Sum(p => p.Montant < 0 ? -p.Montant : 0m),
                g.Sum(p => p.Montant > 0 ? p.Montant : 0m),
                g.Count()))
            .ToListAsync(annulation);

    // Page de paiements, du plus récent au plus ancien, après le curseur. La borne « date <= curseur » sert de
    // condition d'index : mesurée à 0,1 ms au lieu de 19 ms au milieu de 104 500 paiements (database/perf).
    public async Task<IReadOnlyList<Paiement>> PaiementsAsync(CriteresPaiements criteres, CancellationToken annulation)
    {
        var paiements = await Paiements(annulation);
        if (criteres.Debut is { } debut)
        {
            paiements = paiements.Where(p => p.DateOperation >= debut);
        }

        if (criteres.Fin is { } fin)
        {
            paiements = paiements.Where(p => p.DateOperation <= fin);
        }

        if (criteres.Categories is { } categories)
        {
            paiements = paiements.Where(p => categories.Contains(p.IdCategorie));
        }

        if (criteres.Comptes is { } comptes)
        {
            paiements = paiements.Where(p => comptes.Contains(p.IdCompte));
        }

        if (criteres.Statut is { } statut)
        {
            paiements = paiements.Where(p => p.Statut == statut);
        }

        if (criteres.Apres is { } apres)
        {
            paiements = paiements.Where(p => p.DateOperation <= apres.Date && (p.DateOperation < apres.Date || p.IdPaiement < apres.Id));
        }

        return await paiements
            .OrderByDescending(p => p.DateOperation)
            .ThenByDescending(p => p.IdPaiement)
            .Take(criteres.Taille)
            .ToListAsync(annulation);
    }

    // Tous les paiements.
    public async Task<IReadOnlyList<Paiement>> TousLesPaiementsAsync(CancellationToken annulation) =>
        await (await Paiements(annulation)).OrderBy(p => p.DateOperation).ThenBy(p => p.IdPaiement).ToListAsync(annulation);

    // Tous les choix gardés.
    public async Task<IReadOnlyList<ChoixAttente>> TousLesChoixAttenteAsync(CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).ChoixAttente.AsNoTracking()
            .OrderBy(c => c.CreeLe).ThenBy(c => c.IdChoix).ToListAsync(annulation);

    // Débits comptabilisés des marchands donnés, du plus ancien au plus récent.
    public async Task<IReadOnlyList<DebitEnregistre>> LireAsync(IReadOnlyCollection<string> clesMarchand, DateOnly depuis, CancellationToken annulation)
    {
        if (clesMarchand.Count == 0)
        {
            return [];
        }

        var paiements = await (await Paiements(annulation))
            .Where(p => p.Statut == StatutPaiement.Comptabilise && p.Montant < 0 && p.CleMarchand != null
                && clesMarchand.Contains(p.CleMarchand) && p.DateOperation >= depuis)
            .OrderBy(p => p.DateOperation)
            .ThenBy(p => p.IdPaiement)
            .ToListAsync(annulation);
        return paiements.Select(EnregistrerPaiements.EnDebit).OfType<DebitEnregistre>().ToList();
    }

    // Paiements filtrés par période, devise et comptes.
    private static IQueryable<Paiement> Filtrer(IQueryable<Paiement> paiements, CriteresStatistiques criteres)
    {
        var devise = criteres.Devise;
        var filtres = paiements.Where(p => p.DateOperation >= criteres.Debut && p.DateOperation <= criteres.Fin && p.Devise == devise);
        return criteres.Comptes is { } comptes ? filtres.Where(p => comptes.Contains(p.IdCompte)) : filtres;
    }

    // Paiements sans suivi, dans la transaction de l'utilisateur courant.
    private async Task<IQueryable<Paiement>> Paiements(CancellationToken annulation) =>
        (await unite.ContexteAsync(annulation)).Paiements.AsNoTracking();
}
