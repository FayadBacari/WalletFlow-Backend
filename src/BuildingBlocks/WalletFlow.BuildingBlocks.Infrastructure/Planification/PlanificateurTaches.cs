using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.BuildingBlocks.Infrastructure.Planification;

// Tâche récurrente (synchronisation quotidienne, purges, inactivité). Elle doit rester courte :
// elle dépose des messages durables, et c'est leur traitement qui fait le travail, avec reprises.
public interface ITachePlanifiee
{
    // Nom de la tâche, présent dans commun.tache_planifiee.
    string Nom { get; }

    // Date de la prochaine exécution, calculée à partir de maintenant.
    DateTimeOffset ProchaineExecution(DateTimeOffset maintenant);

    // Exécute la tâche.
    Task ExecuterAsync(CancellationToken annulation);
}

// Réglages du planificateur.
public sealed class OptionsPlanification
{
    public bool Actif { get; set; } = true;

    public TimeSpan Intervalle { get; set; } = TimeSpan.FromMinutes(5);
}

// Lance les tâches à l'heure. Chaque exécution est réclamée par une mise à jour atomique dans la base :
// avec plusieurs instances de l'API, une seule gagne. La réclamation pose un bail ; la date suivante n'est
// écrite qu'après le succès. Une exécution interrompue (arrêt, panne) ou en échec est donc reprise à
// l'expiration du bail, au lieu d'être perdue jusqu'au lendemain.
public sealed partial class PlanificateurTaches(
    IEnumerable<ITachePlanifiee> taches,
    SourceDonneesSysteme source,
    TimeProvider horloge,
    IOptions<OptionsPlanification> options,
    ILogger<PlanificateurTaches> logger) : BackgroundService
{
    // Durée du bail : une tâche dure bien moins (elle dépose des messages) ; c'est aussi le délai de reprise.
    public static readonly TimeSpan Bail = TimeSpan.FromMinutes(15);

    // Boucle de vérification.
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Actif)
        {
            return;
        }

        using var minuterie = new PeriodicTimer(options.Value.Intervalle, horloge);
        do
        {
            foreach (var tache in taches)
            {
                try
                {
                    await TenterAsync(tache, stoppingToken);
                }
#pragma warning disable CA1031 // Une panne (base indisponible, délai dépassé) ne doit jamais arrêter l'API : nouvel essai au prochain tour.
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    ReclamationImpossible(logger, tache.Nom, exception);
                }
            }
        }
        while (await minuterie.WaitForNextTickAsync(stoppingToken));
    }

    // Réclame la tâche si son heure est venue, l'exécute sous bail, puis fixe sa prochaine exécution.
    public async Task<bool> TenterAsync(ITachePlanifiee tache, CancellationToken annulation)
    {
        var maintenant = horloge.GetUtcNow();
        if (await ReclamerAsync(tache.Nom, maintenant, maintenant + Bail, annulation) is not { } jeton)
        {
            return false;
        }

        try
        {
            await tache.ExecuterAsync(annulation);
        }
#pragma warning disable CA1031 // Une tâche en échec, même par un délai dépassé, ne doit pas arrêter le planificateur : elle est reprise à la fin du bail.
        catch (Exception exception) when (!annulation.IsCancellationRequested)
#pragma warning restore CA1031
        {
            TacheEchouee(logger, tache.Nom, exception);
            return false;
        }

        await TerminerAsync(tache.Nom, jeton, tache.ProchaineExecution(horloge.GetUtcNow()), annulation);
        return true;
    }

    // Pose le bail si l'échéance (ou un bail précédent) est passée ; renvoie la date enregistrée, qui sert de
    // jeton, ou null si une autre instance tient la tâche.
    private async Task<DateTimeOffset?> ReclamerAsync(string nom, DateTimeOffset maintenant, DateTimeOffset finBail, CancellationToken annulation)
    {
        await using var commande = source.Source.CreateCommand(
            "UPDATE commun.tache_planifiee SET prochaine_execution_le = $1 WHERE nom = $2 AND prochaine_execution_le <= $3 RETURNING prochaine_execution_le");
        commande.Parameters.AddWithValue(finBail);
        commande.Parameters.AddWithValue(nom);
        commande.Parameters.AddWithValue(maintenant);
        return await commande.ExecuteScalarAsync(annulation) is DateTime fin ? new DateTimeOffset(fin, TimeSpan.Zero) : null;
    }

    // Fixe la prochaine exécution, seulement si le bail est toujours le nôtre.
    private async Task TerminerAsync(string nom, DateTimeOffset jeton, DateTimeOffset prochaine, CancellationToken annulation)
    {
        await using var commande = source.Source.CreateCommand(
            "UPDATE commun.tache_planifiee SET prochaine_execution_le = $1 WHERE nom = $2 AND prochaine_execution_le = $3");
        commande.Parameters.AddWithValue(prochaine);
        commande.Parameters.AddWithValue(nom);
        commande.Parameters.AddWithValue(jeton);
        await commande.ExecuteNonQueryAsync(annulation);
    }

    [LoggerMessage(EventId = 1102, Level = LogLevel.Warning, Message = "La tâche planifiée {Nom} n'a pas pu être réclamée ; nouvel essai au prochain tour.")]
    private static partial void ReclamationImpossible(ILogger logger, string nom, Exception exception);

    [LoggerMessage(EventId = 1101, Level = LogLevel.Error, Message = "La tâche planifiée {Nom} a échoué ; nouvel essai à la fin du bail (15 minutes).")]
    private static partial void TacheEchouee(ILogger logger, string nom, Exception exception);
}

// Calcul des heures d'exécution quotidiennes, en heure de Paris.
public static class Calendrier
{
    // Prochaine occurrence de l'heure donnée (heure de Paris), strictement après maintenant, exprimée en UTC
    // (PostgreSQL n'accepte que des dates UTC pour timestamptz).
    public static DateTimeOffset ProchaineHeureParis(DateTimeOffset maintenant, TimeOnly heure)
    {
        var localeMaintenant = TimeZoneInfo.ConvertTime(maintenant, DatesParis.Fuseau);
        var candidat = localeMaintenant.Date.Add(heure.ToTimeSpan());
        if (candidat <= localeMaintenant.DateTime)
        {
            candidat = candidat.AddDays(1);
        }

        return new DateTimeOffset(candidat, DatesParis.Fuseau.GetUtcOffset(candidat)).ToUniversalTime();
    }
}
