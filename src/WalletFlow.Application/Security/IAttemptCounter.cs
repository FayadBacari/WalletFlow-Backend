namespace WalletFlow.Application.Security;

// Compte les essais d'une limite de débit, dans sa fenêtre glissante (SS §6). Implémenté dans la couche Infrastructure, en base :
// toutes les instances de l'API partagent les compteurs. Seule une empreinte de la limite et de ce qu'elle compte est gardée.
public interface IAttemptCounter
{
    // Compte un essai de plus pour ce que la limite compte (une adresse IP, une adresse e-mail, un utilisateur), s'il en reste.
    // Des essais simultanés ne dépassent jamais la limite ensemble. Un essai refusé ne compte pas.
    Task<AttemptCount> TryCountAsync(AttemptLimit limit, string countedKey, CancellationToken cancellationToken = default);

    // Efface les essais de plus d'un jour, et renvoie leur nombre : aucune limite ne compte au-delà.
    Task<int> DeleteOldAttemptsAsync(CancellationToken cancellationToken = default);
}

// Ce que le compte d'un essai a donné : accepté, ou refusé jusqu'au moment où un essai se libère.
public sealed record AttemptCount(bool IsAccepted, DateTime? FreeAt);
