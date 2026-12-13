using Microsoft.Extensions.DependencyInjection;
using WalletFlow.BuildingBlocks.Infrastructure.Utilisateurs;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.BuildingBlocks.Infrastructure.Messagerie;

// Exécute un traitement d'arrière-plan au nom d'un utilisateur, dans une portée d'injection neuve :
// l'utilisateur est posé avant toute ouverture de transaction, donc la RLS s'applique (§4).
public sealed class ExecuteurUtilisateur(IServiceScopeFactory portees)
{
    // Résout le service dans une nouvelle portée, pose l'utilisateur, puis exécute le travail.
    public async Task ExecuterAsync<TService>(Guid idUtilisateur, Func<TService, Task> travail)
        where TService : notnull
    {
        await using var portee = portees.CreateAsyncScope();
        portee.ServiceProvider.GetRequiredService<UtilisateurCourant>().DefinirId(new IdUtilisateur(idUtilisateur));
        await travail(portee.ServiceProvider.GetRequiredService<TService>());
    }
}
