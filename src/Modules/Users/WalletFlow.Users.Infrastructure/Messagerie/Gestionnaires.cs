using Microsoft.Extensions.DependencyInjection;
using WalletFlow.BuildingBlocks.Infrastructure.Journal;
using WalletFlow.BuildingBlocks.Infrastructure.Messagerie;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using WalletFlow.Users.Application.Cas;
using WalletFlow.Users.Contracts;
using Wolverine.ErrorHandling;
using Wolverine.Runtime.Handlers;

namespace WalletFlow.Users.Infrastructure.Messagerie;

// Traitement de la suppression d'un compte (RG-RGPD-02) : repris avec des délais croissants jusqu'à réussir ;
// la tâche quotidienne relance aussi les suppressions en souffrance.
public static class GestionnaireSuppressionCompte
{
    // Politique de reprise propre à ce message.
    public static void Configure(HandlerChain chaine) =>
        chaine.OnAnyException()
            .RetryWithCooldown(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30))
            .Then.ScheduleRetry(
                TimeSpan.FromMinutes(5),
                TimeSpan.FromMinutes(30),
                TimeSpan.FromHours(2),
                TimeSpan.FromHours(6),
                TimeSpan.FromHours(12));

    // Supprime le compte au nom de son utilisateur.
    public static async Task Handle(SuppressionCompteDemandee message, ExecuteurUtilisateur executeur, JournalSecurite journal, CancellationToken annulation)
    {
        var supprime = false;
        await executeur.ExecuterAsync<SupprimerCompte>(message.IdUtilisateur, async cas => supprime = await cas.ExecuterAsync(annulation));
        if (supprime)
        {
            journal.SuppressionCompteTerminee(message.IdUtilisateur);
        }
    }
}

// Tâche quotidienne des comptes inactifs (RG-RGPD-04), à 4 h 30, heure de Paris.
public sealed class TacheInactivite(IServiceScopeFactory portees, JournalSecurite journal) : ITachePlanifiee
{
    public string Nom => "users.inactivite";

    // Prochaine exécution.
    public DateTimeOffset ProchaineExecution(DateTimeOffset maintenant) =>
        Calendrier.ProchaineHeureParis(maintenant, new TimeOnly(4, 30));

    // Exécute le traitement dans sa propre portée ; chaque suppression décidée pour inactivité va au journal (§9).
    public async Task ExecuterAsync(CancellationToken annulation)
    {
        await using var portee = portees.CreateAsyncScope();
        var bilan = await portee.ServiceProvider.GetRequiredService<TraiterInactivite>().ExecuterAsync(annulation);
        foreach (var id in bilan.SuppressionsDemandees)
        {
            journal.SuppressionCompteDemandee(id, "inactivité");
        }
    }
}
