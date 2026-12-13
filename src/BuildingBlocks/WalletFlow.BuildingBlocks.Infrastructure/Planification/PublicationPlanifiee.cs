using Microsoft.Extensions.DependencyInjection;
using Wolverine;

namespace WalletFlow.BuildingBlocks.Infrastructure.Planification;

// Publication depuis une tâche planifiée (singleton) : le bus de messages est propre à une portée, il est donc
// pris dans une portée neuve à chaque publication au lieu d'être gardé pour toute la vie de l'application.
public sealed class PublicationPlanifiee(IServiceScopeFactory portees)
{
    // Publie le message dans une portée créée pour lui.
    public async Task PublierAsync<T>(T message)
        where T : class
    {
        await using var portee = portees.CreateAsyncScope();
        await portee.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(message);
    }
}
