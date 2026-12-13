using WalletFlow.Banking.Contracts;
using WalletFlow.BuildingBlocks.Infrastructure.Messagerie;
using WalletFlow.Ledger.Application.Cas;
using Wolverine.ErrorHandling;
using Wolverine.Runtime.Handlers;

namespace WalletFlow.Ledger.Infrastructure.Messagerie;

// Paiements reçus de Banking et connexions supprimées, traités au nom de leur utilisateur.
public static class GestionnairePaiements
{
    // Reprises sur place d'abord, pour garder l'ordre des paquets d'une même synchronisation.
    public static void Configure(HandlerChain chaine) =>
        chaine.OnAnyException()
            .RetryWithCooldown(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30))
            .Then.ScheduleRetry(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2));

    // Enregistre un paquet de paiements.
    public static Task Handle(PaiementsRecus message, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<EnregistrerPaiements>(message.IdUtilisateur, cas => cas.ExecuterAsync(message, annulation));

    // Supprime les paiements d'une connexion supprimée.
    public static Task Handle(ConnexionSupprimee message, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<SupprimerPaiementsConnexion>(message.IdUtilisateur, cas => cas.ExecuterAsync(message, annulation));
}
