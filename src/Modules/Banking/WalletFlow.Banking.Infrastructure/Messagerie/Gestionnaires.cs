using WalletFlow.Banking.Application;
using WalletFlow.Banking.Application.Cas;
using WalletFlow.Banking.Application.Ports;
using WalletFlow.BuildingBlocks.Infrastructure.Journal;
using WalletFlow.BuildingBlocks.Infrastructure.Messagerie;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using Wolverine;
using Wolverine.ErrorHandling;
using Wolverine.Runtime.Handlers;

namespace WalletFlow.Banking.Infrastructure.Messagerie;

// Callbacks de Salt Edge : relecture de la connexion au nom de son utilisateur. Une panne du fournisseur est
// reprise avec des délais croissants (RG-SYN-08).
public static class GestionnaireCallbacks
{
    // Politique de reprise.
    public static void Configure(HandlerChain chaine) => Reprises(chaine, TimeSpan.FromSeconds(10));

    // Reprises des pannes du fournisseur. Une synchronisation déjà en cours n'est pas une erreur : elle est priée
    // de recommencer une fois finie (bail de synchronisation).
    internal static void Reprises(HandlerChain chaine, TimeSpan premierDelai)
    {
        chaine.OnAnyException()
            .RetryWithCooldown(premierDelai, TimeSpan.FromMinutes(1))
            .Then.ScheduleRetry(TimeSpan.FromMinutes(10), TimeSpan.FromHours(1), TimeSpan.FromHours(6));
    }

    // Synchronise la connexion signalée ; les étapes intermédiaires (notify) sont ignorées.
    public static async Task Handle(CallbackRecu message, ExecuteurUtilisateur executeur, JournalSecurite journal, IMessageBus bus, CancellationToken annulation)
    {
        if (string.Equals(message.Type, "notify", StringComparison.Ordinal))
        {
            return;
        }

        await executeur.ExecuterAsync<SynchroniserConnexion>(message.IdUtilisateur, async cas =>
        {
            var resultat = await cas.ExecuterAsync(message.IdentifiantConnexion, annulation);
            await TerminerAsync(journal, bus, message.IdUtilisateur, resultat);
        });
    }

    // Relance différée : relit la connexion si le signal n'a pas été traité, sinon ne fait rien.
    public static async Task Handle(RelanceSynchroDemandee message, ExecuteurUtilisateur executeur, JournalSecurite journal, IMessageBus bus, CancellationToken annulation) =>
        await executeur.ExecuterAsync<SynchroniserConnexion>(message.IdUtilisateur, async cas =>
            await TerminerAsync(journal, bus, message.IdUtilisateur, await cas.RelancerAsync(message.IdConnexion, annulation)));

    // Journalise l'issue ; une synchronisation trouvée occupée programme sa relance différée, pour que le signal
    // ne soit pas perdu si celle qui tient le bail s'arrête sans le traiter.
    internal static async Task TerminerAsync(JournalSecurite journal, IMessageBus bus, Guid idUtilisateur, ResultatSynchro resultat)
    {
        Journaliser(journal, idUtilisateur, resultat);
        if (resultat is { Issue: IssueSynchro.Redemandee, IdConnexion: { } idConnexion })
        {
            await bus.ScheduleAsync(new RelanceSynchroDemandee(idUtilisateur, idConnexion), SynchroniserConnexion.DelaiRelance);
        }
    }

    // Journal de sécurité des issues notables : création, renouvellement effectif du consentement, refus.
    internal static void Journaliser(JournalSecurite journal, Guid idUtilisateur, ResultatSynchro resultat)
    {
        if (resultat.Renouvelee && resultat.IdConnexion is { } renouvelee)
        {
            journal.ConnexionRenouvelee(idUtilisateur, renouvelee);
        }

        switch (resultat.Issue)
        {
            case IssueSynchro.Creee when resultat.IdConnexion is { } creee:
                journal.ConnexionCreee(idUtilisateur, creee);
                break;
            case IssueSynchro.Refusee:
                journal.CallbackRejete("connexion d'un autre client");
                break;
            case IssueSynchro.BanqueDejaConnectee:
                journal.AccesRefuse(idUtilisateur, "seconde connexion à une banque déjà connectée, révoquée");
                break;
            case IssueSynchro.LimiteAtteinte:
                journal.LimiteAtteinte(idUtilisateur, "limite-connexions");
                break;
        }
    }
}

// Vérification quotidienne : répartie en un message par connexion, puis traitée au nom de chaque utilisateur.
public static class GestionnaireVerification
{
    // Politique de reprise.
    public static void Configure(HandlerChain chaine) => GestionnaireCallbacks.Reprises(chaine, TimeSpan.FromSeconds(30));

    // Un message par connexion.
    public static async Task Handle(VerificationQuotidienneDemandee message, IRegistreBanking registre, IMessageBus bus, CancellationToken annulation)
    {
        foreach (var (idUtilisateur, idConnexion) in await registre.LireConnexionsAsync(annulation))
        {
            await bus.PublishAsync(new VerificationConnexionDemandee(idUtilisateur, idConnexion));
        }
    }

    // Vérifie une connexion au nom de son utilisateur.
    public static async Task Handle(VerificationConnexionDemandee message, ExecuteurUtilisateur executeur, JournalSecurite journal, IMessageBus bus, CancellationToken annulation) =>
        await executeur.ExecuterAsync<VerifierConnexion>(message.IdUtilisateur, async cas =>
        {
            if (await cas.ExecuterAsync(message.IdConnexion, annulation) is { } resultat)
            {
                await GestionnaireCallbacks.TerminerAsync(journal, bus, message.IdUtilisateur, resultat);
            }
        });
}

// Tâche quotidienne des connexions (RG-SYN-02, RG-ALE-05), à 6 h, heure de Paris.
public sealed class TacheVerificationQuotidienne(PublicationPlanifiee publication, TimeProvider horloge) : ITachePlanifiee
{
    public string Nom => "banking.verification_quotidienne";

    // Prochaine exécution.
    public DateTimeOffset ProchaineExecution(DateTimeOffset maintenant) =>
        Calendrier.ProchaineHeureParis(maintenant, new TimeOnly(6, 0));

    // Dépose le message de répartition.
    public async Task ExecuterAsync(CancellationToken annulation) =>
        await publication.PublierAsync(new VerificationQuotidienneDemandee(horloge.GetUtcNow()));
}
