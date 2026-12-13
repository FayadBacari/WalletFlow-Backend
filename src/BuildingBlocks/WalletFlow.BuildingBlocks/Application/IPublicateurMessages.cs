namespace WalletFlow.BuildingBlocks.Application;

// Dépôt d'un message durable en dehors d'une transaction métier : tâches planifiées qui répartissent le travail.
// Le traitement de chaque message est idempotent, car un message peut être déposé deux fois après une panne.
public interface IPublicateurMessages
{
    // Dépose un message durable.
    ValueTask PublierAsync<T>(T message)
        where T : class;
}
