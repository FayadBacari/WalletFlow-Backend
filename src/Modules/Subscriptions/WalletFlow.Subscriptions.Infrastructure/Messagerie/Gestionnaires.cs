using WalletFlow.BuildingBlocks.Infrastructure.Messagerie;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using WalletFlow.Ledger.Contracts;
using WalletFlow.Subscriptions.Application;
using WalletFlow.Subscriptions.Application.Cas;
using WalletFlow.Subscriptions.Application.Ports;
using Wolverine;

namespace WalletFlow.Subscriptions.Infrastructure.Messagerie;

// Débits enregistrés et paiements supprimés par le Ledger, traités au nom de leur utilisateur.
public static class GestionnaireDebits
{
    // Rattache les débits, détecte les abonnements et publie les alertes.
    public static Task Handle(PaiementsEnregistres message, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<SuivreAbonnements>(message.IdUtilisateur, cas => cas.ExecuterAsync(message, annulation));

    // Retire les prélèvements des paiements supprimés.
    public static Task Handle(PaiementsSupprimes message, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<OublierPaiements>(message.IdUtilisateur, cas => cas.ExecuterAsync(message, annulation));
}

// Recalcul quotidien de l'activité des abonnements (RG-ABO-07).
public static class GestionnaireActivite
{
    // Un message par utilisateur qui a un abonnement actif ; les autres n'ont rien à recalculer.
    public static async Task Handle(ActiviteQuotidienneDemandee message, IRegistreSubscriptions registre, IMessageBus bus, CancellationToken annulation)
    {
        foreach (var idUtilisateur in await registre.LireUtilisateursActifsAsync(annulation))
        {
            await bus.PublishAsync(new ActiviteAbonnementsDemandee(idUtilisateur));
        }
    }

    // Recalcule l'activité des abonnements d'un utilisateur.
    public static Task Handle(ActiviteAbonnementsDemandee message, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<ActualiserActivite>(message.IdUtilisateur, cas => cas.ExecuterAsync(annulation));
}

// Tâche quotidienne de l'activité des abonnements, à 5 h, heure de Paris.
public sealed class TacheActiviteQuotidienne(PublicationPlanifiee publication, TimeProvider horloge) : ITachePlanifiee
{
    public string Nom => "subscriptions.activite_quotidienne";

    // Prochaine exécution.
    public DateTimeOffset ProchaineExecution(DateTimeOffset maintenant) =>
        Calendrier.ProchaineHeureParis(maintenant, new TimeOnly(5, 0));

    // Dépose le message de répartition.
    public async Task ExecuterAsync(CancellationToken annulation) =>
        await publication.PublierAsync(new ActiviteQuotidienneDemandee(horloge.GetUtcNow()));
}
