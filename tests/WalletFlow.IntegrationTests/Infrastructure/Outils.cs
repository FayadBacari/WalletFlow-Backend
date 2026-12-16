using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace WalletFlow.IntegrationTests.Infrastructure;

// Outils communs des tests d'intégration.
public static class Outils
{
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);

    // Racine du dépôt, retrouvée en remontant jusqu'à WalletFlow.slnx. [CallerFilePath] ne convient pas : en CI,
    // les chemins sources compilés deviennent « /_/… » (compilation déterministe).
    public static string DossierDepot()
    {
        for (var dossier = new DirectoryInfo(AppContext.BaseDirectory); dossier is not null; dossier = dossier.Parent)
        {
            if (File.Exists(Path.Combine(dossier.FullName, "WalletFlow.slnx")))
            {
                return dossier.FullName;
            }
        }

        throw new DirectoryNotFoundException("WalletFlow.slnx introuvable au-dessus de " + AppContext.BaseDirectory);
    }

    // Attend qu'une condition devienne vraie (traitements asynchrones de Wolverine).
    public static async Task AttendreAsync(Func<Task<bool>> condition, TimeSpan? delai = null, string? description = null)
    {
        var limite = DateTime.UtcNow + (delai ?? TimeSpan.FromSeconds(30));
        while (DateTime.UtcNow < limite)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Condition non atteinte : " + (description ?? "?"));
    }

    // Attend que Wolverine ait traité tous les messages dont le corps contient la marque (identifiant d'un
    // utilisateur, d'une connexion). Un message publié est dans la boîte de réception durable dès sa publication,
    // et n'y reste « Incoming » ou « Scheduled » que tant qu'il n'est pas traité : une vérification négative
    // (« rien n'a été créé ») ne dépend donc pas d'un délai fixe.
    public static Task AttendreMessagesTraitesAsync(this EnvironnementTests environnement, string marque, TimeSpan? delai = null) =>
        AttendreAsync(
            async () => await environnement.ValeurAsync<long>(
                "SELECT count(*) FROM wolverine.wolverine_incoming_envelopes WHERE status <> 'Handled' AND position(convert_to($1, 'UTF8') IN body) > 0",
                marque) == 0,
            delai,
            "messages traités pour " + marque);

    // Valeur unique lue avec une requête SQL en superutilisateur.
    public static async Task<T?> ValeurAsync<T>(this EnvironnementTests environnement, string sql, params object[] parametres)
    {
        await using var source = NpgsqlDataSource.Create(environnement.ChaineSuper);
        await using var commande = source.CreateCommand(sql);
        foreach (var parametre in parametres)
        {
            commande.Parameters.Add(new NpgsqlParameter { Value = parametre });
        }

        var resultat = await commande.ExecuteScalarAsync();
        return resultat is null or DBNull ? default : (T)Convert.ChangeType(resultat, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    // Transactions d'un module restées ouvertes sans rien faire depuis plus d'une seconde. Les tests menés en parallèle
    // partagent la base, donc deux choses ne comptent pas : les autres schémas, et les lectures d'existence qu'un module
    // demande à un autre (IComptesBancaires…), ouvertes le temps de son traitement, que certains tests ralentissent exprès.
    public static async Task<string?> TransactionsEnAttenteAsync(this EnvironnementTests environnement, string schema) =>
        await environnement.ValeurAsync<string>(
            """
            SELECT coalesce(string_agg(query, ' | '), '') FROM pg_catalog.pg_stat_activity
            WHERE datname = pg_catalog.current_database() AND pg_catalog.strpos(query, $1) > 0 AND query NOT LIKE 'SELECT EXISTS%'
              AND state LIKE 'idle in transaction%' AND now() - state_change > interval '1 second'
            """,
            schema + ".");

    // Exécute une commande SQL en superutilisateur.
    public static async Task ExecuterAsync(this EnvironnementTests environnement, string sql, params object[] parametres)
    {
        await using var source = NpgsqlDataSource.Create(environnement.ChaineSuper);
        await using var commande = source.CreateCommand(sql);
        foreach (var parametre in parametres)
        {
            commande.Parameters.Add(new NpgsqlParameter { Value = parametre });
        }

        await commande.ExecuteNonQueryAsync();
    }

    // Lit le code d'erreur d'un ProblemDetails.
    public static async Task<string?> CodeErreurAsync(this HttpResponseMessage reponse)
    {
        var probleme = await reponse.Content.ReadFromJsonAsync<JsonElement>(Json);
        return probleme.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    // Crée un utilisateur prêt à l'emploi (profil créé, CGU acceptées) et renvoie son client HTTP.
    public static async Task<HttpClient> UtilisateurPretAsync(this EnvironnementTests environnement, string? sub = null)
    {
        var client = environnement.Api.ClientPour(environnement.Jetons.Creer(sub ?? Guid.NewGuid().ToString()));
        using var reponse = await client.PostAsJsonAsync("/v1/me/cgu", new { version = "2026-12" });
        reponse.EnsureSuccessStatusCode();
        return client;
    }
}
