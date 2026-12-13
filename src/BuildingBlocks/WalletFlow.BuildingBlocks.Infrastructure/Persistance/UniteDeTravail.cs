using Microsoft.EntityFrameworkCore;
using WalletFlow.BuildingBlocks.Application;
using Wolverine.EntityFrameworkCore;
using Wolverine.Runtime;

namespace WalletFlow.BuildingBlocks.Infrastructure.Persistance;

// Transaction d'un module au nom de l'utilisateur courant (ADR 0002, ADR 0005, §4).
// La transaction s'ouvre au premier accès, l'utilisateur est posé aussitôt pour la RLS avec
// set_config(..., true), donc en local à la transaction : une connexion rendue au pool ne garde rien.
// Les événements publiés sont écrits dans cette même transaction (outbox Wolverine).
public abstract class UniteDeTravail<TContexte>(
    TContexte contexte,
    IDbContextOutbox<TContexte> outbox,
    IUtilisateurCourant utilisateur) : IUniteDeTravail
    where TContexte : DbContext
{
    // Contexte EF pour suivre des ajouts et suppressions, écrits à la validation. Toute requête passe par
    // ContexteAsync : la garde de transaction refuse une requête hors transaction.
    public TContexte Contexte => contexte;

    // Contexte EF dans une transaction où l'utilisateur courant est posé.
    public async ValueTask<TContexte> ContexteAsync(CancellationToken annulation)
    {
        if (contexte.Database.CurrentTransaction is null)
        {
            await contexte.Database.BeginTransactionAsync(annulation);
            var sub = utilisateur.SubKeycloak ?? string.Empty;
            var id = utilisateur.EstConnu ? utilisateur.Id.ToString() : string.Empty;
            await contexte.Database.ExecuteSqlAsync(
                $"SELECT pg_catalog.set_config('app.sub_keycloak', {sub}, true), pg_catalog.set_config('app.utilisateur_id', {id}, true)",
                annulation);
        }

        return contexte;
    }

    // Écrit l'événement dans la transaction ; il ne partira qu'après validation.
    public async ValueTask PublierAsync<T>(T evenement)
        where T : class
    {
        await ContexteAsync(CancellationToken.None);
        await outbox.PublishAsync(evenement);
    }

    // Enregistre, valide puis envoie les événements. Une même demande peut valider plusieurs fois (lectures
    // validées avant un appel externe, import par paquets) : chaque validation envoie les événements publiés
    // depuis la précédente, alors que Wolverine, par défaut, ignore tout envoi après le premier.
    public async Task ValiderAsync(CancellationToken annulation)
    {
        await ContexteAsync(annulation);
        await outbox.SaveChangesAndFlushMessagesAsync(MultiFlushMode.AllowMultiples, annulation);
    }
}
