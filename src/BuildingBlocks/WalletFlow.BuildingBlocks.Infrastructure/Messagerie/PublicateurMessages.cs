using WalletFlow.BuildingBlocks.Application;
using Wolverine;

namespace WalletFlow.BuildingBlocks.Infrastructure.Messagerie;

// Dépôt de messages durables par Wolverine (files locales persistées dans PostgreSQL).
public sealed class PublicateurMessages(IMessageBus bus) : IPublicateurMessages
{
    // Dépose le message ; il est enregistré avant que la méthode ne rende la main.
    public ValueTask PublierAsync<T>(T message)
        where T : class => bus.PublishAsync(message);
}
