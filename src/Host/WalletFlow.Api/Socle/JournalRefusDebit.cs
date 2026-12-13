using System.Collections.Concurrent;
using System.Security.Claims;
using Npgsql;
using WalletFlow.BuildingBlocks.Infrastructure.Journal;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;

namespace WalletFlow.Api.Socle;

// Journal des refus de débit (429, §9) : une ligne au plus par client et par minute, pour qu'un client qui
// insiste ne remplisse pas les journaux. L'utilisateur y figure par son identifiant interne, lu au nom de son
// jeton (RLS) puisque la session n'est pas encore ouverte à ce stade de la requête.
public sealed class JournalRefusDebit(JournalSecurite journal, SourceDonneesApi source, TimeProvider horloge)
{
    // Intervalle minimal entre deux lignes d'un même client.
    public static readonly TimeSpan Intervalle = TimeSpan.FromMinutes(1);

    // Nombre de clients retenus avant de tout oublier, pour borner la mémoire.
    private const int ClientsMax = 10_000;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _derniers = new(StringComparer.Ordinal);

    // Note le refus s'il n'a pas déjà été noté pour ce client dans la minute. Des refus simultanés d'un même
    // client ne donnent qu'une ligne : seul celui qui réussit à inscrire la date l'écrit.
    public async ValueTask NoterAsync(HttpContext http, CancellationToken annulation)
    {
        var maintenant = horloge.GetUtcNow();
        var sub = http.User.FindFirstValue("sub");
        var cle = sub is null ? Securite.CleAdresse(http) : "u:" + sub;
        if (_derniers.Count >= ClientsMax)
        {
            _derniers.Clear();
        }

        if (!Reserver(cle, maintenant))
        {
            return;
        }

        journal.LimiteAtteinte(sub is null ? null : await IdentifiantAsync(sub, annulation), "débit");
    }

    // Inscrit la date du refus si le dernier refus noté de ce client a plus d'une minute ; faux si un autre refus
    // a été noté dans la minute, y compris par une requête concurrente.
    private bool Reserver(string cle, DateTimeOffset maintenant)
    {
        while (true)
        {
            if (!_derniers.TryGetValue(cle, out var dernier))
            {
                if (_derniers.TryAdd(cle, maintenant))
                {
                    return true;
                }
            }
            else if (maintenant - dernier < Intervalle)
            {
                return false;
            }
            else if (_derniers.TryUpdate(cle, maintenant, dernier))
            {
                return true;
            }
        }
    }

    // Identifiant interne de l'utilisateur du jeton, lu dans une transaction qui pose son sub pour la RLS ;
    // inconnu si la base ne répond pas, pour que le refus reste un 429.
    private async Task<Guid?> IdentifiantAsync(string sub, CancellationToken annulation)
    {
        try
        {
            return await LireIdentifiantAsync(sub, annulation);
        }
        catch (NpgsqlException)
        {
            return null;
        }
    }

    // Lecture de l'identifiant interne.
    private async Task<Guid?> LireIdentifiantAsync(string sub, CancellationToken annulation)
    {
        await using var connexion = await source.Source.OpenConnectionAsync(annulation);
        await using var transaction = await connexion.BeginTransactionAsync(annulation);
        await using var lot = new NpgsqlBatch(connexion, transaction);
        var contexte = new NpgsqlBatchCommand("SELECT pg_catalog.set_config('app.sub_keycloak', $1, true)");
        contexte.Parameters.AddWithValue(sub);
        var lecture = new NpgsqlBatchCommand("SELECT id_utilisateur FROM users.utilisateur WHERE sub_keycloak = $1");
        lecture.Parameters.AddWithValue(sub);
        lot.BatchCommands.Add(contexte);
        lot.BatchCommands.Add(lecture);
        await using var lecteur = await lot.ExecuteReaderAsync(annulation);
        await lecteur.NextResultAsync(annulation);
        return await lecteur.ReadAsync(annulation) ? lecteur.GetGuid(0) : null;
    }
}
