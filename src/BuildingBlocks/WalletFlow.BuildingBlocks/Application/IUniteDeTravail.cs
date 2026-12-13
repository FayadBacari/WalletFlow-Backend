namespace WalletFlow.BuildingBlocks.Application;

// Transaction d'un module : les écritures et les événements publiés sont validés ensemble (outbox),
// ou abandonnés ensemble.
public interface IUniteDeTravail
{
    // Enregistre un événement d'intégration dans la même transaction que les données.
    ValueTask PublierAsync<T>(T evenement)
        where T : class;

    // Enregistre les changements et les événements, valide la transaction puis envoie les événements.
    Task ValiderAsync(CancellationToken annulation);
}
