using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace WalletFlow.Database;

// Applique les scripts SQL versionnés du schéma (ADR 0006), dans l'ordre de leur numéro.
// Chaque script s'exécute dans une transaction avec son inscription au journal : il est appliqué en entier
// ou pas du tout. Un script déjà appliqué puis modifié est refusé (empreinte SHA-256 différente).
// Un verrou consultatif empêche deux migrations simultanées.
public sealed class Migrateur(NpgsqlDataSource source, TextWriter sortie)
{
    private const long CleVerrou = 7_317_905_151_002_001;

    private static readonly Lazy<IReadOnlyList<ScriptMigration>> ScriptsEmbarques = new(ChargerScripts);

    // Scripts embarqués dans l'assemblage, triés par numéro. Un nom mal formé ou un numéro en double lève
    // InvalidOperationException à la première lecture.
    public static IReadOnlyList<ScriptMigration> Scripts => ScriptsEmbarques.Value;

    // Applique les scripts manquants ; renvoie le nombre de scripts appliqués.
    public async Task<int> AppliquerAsync(CancellationToken annulation)
    {
        var scripts = Scripts;
        await using var connexion = await source.OpenConnectionAsync(annulation);
        await ExecuterAsync(connexion, "SELECT pg_catalog.pg_advisory_lock(" + CleVerrou + ")", annulation);
        int nombre;
        try
        {
            nombre = await AppliquerManquantsAsync(connexion, scripts, annulation);
        }
        catch
        {
            await DeverrouillerSansMasquerAsync(connexion);
            throw;
        }

        await ExecuterAsync(connexion, "SELECT pg_catalog.pg_advisory_unlock(" + CleVerrou + ")", CancellationToken.None);
        return nombre;
    }

    // État du schéma, sans rien créer ni modifier : scripts manquants et scripts modifiés après leur application.
    public async Task<EtatSchema> VerifierAsync(CancellationToken annulation)
    {
        var scripts = Scripts;
        await using var connexion = await source.OpenConnectionAsync(annulation);
        await using var existence = new NpgsqlCommand("SELECT pg_catalog.to_regclass('migration.journal') IS NOT NULL", connexion);
        var journalPresent = (bool)(await existence.ExecuteScalarAsync(annulation))!;
        var appliques = journalPresent ? await LireJournalAsync(connexion, annulation) : [];
        return new EtatSchema(
            [.. scripts.Where(s => !appliques.ContainsKey(s.Numero)).Select(s => s.Numero)],
            [.. scripts.Where(s => appliques.TryGetValue(s.Numero, out var empreinte) && !string.Equals(empreinte, s.Empreinte, StringComparison.Ordinal)).Select(s => s.Numero)]);
    }

    // Scripts lus depuis des ressources « Migrations.NNN_nom.sql » : numéros de trois chiffres, sans doublon,
    // qui se suivent à partir de 1.
    public static IReadOnlyList<ScriptMigration> Construire(IEnumerable<KeyValuePair<string, string>> ressources)
    {
        ArgumentNullException.ThrowIfNull(ressources);
        var scripts = new List<ScriptMigration>();
        foreach (var (ressource, texte) in ressources)
        {
            var nom = ressource.StartsWith("Migrations.", StringComparison.Ordinal) ? ressource["Migrations.".Length..] : ressource;
            if (nom.Length < 9 || nom[3] != '_' || !nom.EndsWith(".sql", StringComparison.Ordinal)
                || !int.TryParse(nom.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var numero) || numero == 0)
            {
                throw new InvalidOperationException($"Nom de script de migration invalide : {ressource} (attendu NNN_nom.sql).");
            }

            var contenu = texte.Replace("\r\n", "\n", StringComparison.Ordinal);
            var empreinte = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contenu)));
            scripts.Add(new ScriptMigration(numero, nom, contenu, empreinte));
        }

        scripts.Sort((a, b) => a.Numero.CompareTo(b.Numero));
        for (var i = 0; i < scripts.Count; i++)
        {
            if (scripts[i].Numero != i + 1)
            {
                throw new InvalidOperationException(
                    $"Les scripts de migration doivent se suivre à partir de 001, sans doublon : {string.Join(", ", scripts.Select(s => s.Nom))}.");
            }
        }

        return scripts;
    }

    // Applique, dans l'ordre, les scripts absents du journal ; refuse un script modifié après son application.
    private async Task<int> AppliquerManquantsAsync(NpgsqlConnection connexion, IReadOnlyList<ScriptMigration> scripts, CancellationToken annulation)
    {
        await PreparerJournalAsync(connexion, annulation);
        var appliques = await LireJournalAsync(connexion, annulation);
        var nombre = 0;
        foreach (var script in scripts)
        {
            if (appliques.TryGetValue(script.Numero, out var empreinte))
            {
                if (!string.Equals(empreinte, script.Empreinte, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Le script {script.Nom} a été modifié après son application : écrire un nouveau script.");
                }

                continue;
            }

            await AppliquerScriptAsync(connexion, script, annulation);
            await sortie.WriteLineAsync($"Appliqué : {script.Nom}");
            nombre++;
        }

        return nombre;
    }

    // Exécute un script et l'inscrit au journal dans la même transaction.
    private static async Task AppliquerScriptAsync(NpgsqlConnection connexion, ScriptMigration script, CancellationToken annulation)
    {
        await using var transaction = await connexion.BeginTransactionAsync(annulation);
#pragma warning disable CA2100 // Script embarqué dans l'assemblage et relu : jamais une entrée utilisateur.
        await using (var commande = new NpgsqlCommand(script.Contenu, connexion, transaction))
#pragma warning restore CA2100
        {
            commande.CommandTimeout = 0;
            await commande.ExecuteNonQueryAsync(annulation);
        }

        await using (var inscription = new NpgsqlCommand(
            "INSERT INTO migration.journal (numero, nom, empreinte, appliquee_le) VALUES ($1, $2, $3, pg_catalog.now())",
            connexion,
            transaction))
        {
            inscription.Parameters.AddWithValue(script.Numero);
            inscription.Parameters.AddWithValue(script.Nom);
            inscription.Parameters.AddWithValue(script.Empreinte);
            await inscription.ExecuteNonQueryAsync(annulation);
        }

        await transaction.CommitAsync(annulation);
    }

    // Crée le journal des migrations s'il n'existe pas encore.
    private static Task PreparerJournalAsync(NpgsqlConnection connexion, CancellationToken annulation) =>
        ExecuterAsync(
            connexion,
            """
            CREATE SCHEMA IF NOT EXISTS migration;
            REVOKE ALL ON SCHEMA migration FROM PUBLIC;
            CREATE TABLE IF NOT EXISTS migration.journal (
                numero       integer     PRIMARY KEY,
                nom          text        NOT NULL,
                empreinte    char(64)    NOT NULL,
                appliquee_le timestamptz NOT NULL
            );
            """,
            annulation);

    // Lit les numéros déjà appliqués et leur empreinte.
    private static async Task<Dictionary<int, string>> LireJournalAsync(NpgsqlConnection connexion, CancellationToken annulation)
    {
        var appliques = new Dictionary<int, string>();
        await using var commande = new NpgsqlCommand("SELECT numero, empreinte FROM migration.journal", connexion);
        await using var lecteur = await commande.ExecuteReaderAsync(annulation);
        while (await lecteur.ReadAsync(annulation))
        {
            appliques[lecteur.GetInt32(0)] = lecteur.GetString(1);
        }

        return appliques;
    }

    // Libère le verrou après un échec sans remplacer l'erreur d'origine : si la connexion est rompue, la fin de
    // la session libère le verrou d'elle-même.
    private static async Task DeverrouillerSansMasquerAsync(NpgsqlConnection connexion)
    {
        try
        {
            await ExecuterAsync(connexion, "SELECT pg_catalog.pg_advisory_unlock(" + CleVerrou + ")", CancellationToken.None);
        }
        catch (DbException)
        {
            // L'erreur d'origine remonte seule.
        }
        catch (InvalidOperationException)
        {
            // Connexion déjà fermée : l'erreur d'origine remonte seule.
        }
    }

    // Exécute une commande sans résultat.
    private static async Task ExecuterAsync(NpgsqlConnection connexion, string sql, CancellationToken annulation)
    {
#pragma warning disable CA2100 // Textes constants de cette classe : jamais une entrée utilisateur.
        await using var commande = new NpgsqlCommand(sql, connexion);
#pragma warning restore CA2100
        await commande.ExecuteNonQueryAsync(annulation);
    }

    // Lit les scripts embarqués « Migrations.NNN_nom.sql ».
    private static IReadOnlyList<ScriptMigration> ChargerScripts()
    {
        var assemblage = typeof(Migrateur).Assembly;
        return Construire(assemblage.GetManifestResourceNames()
            .Where(n => n.StartsWith("Migrations.", StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .Select(n => new KeyValuePair<string, string>(n, Lire(assemblage, n))));
    }

    // Texte d'une ressource embarquée.
    private static string Lire(Assembly assemblage, string ressource)
    {
        using var flux = assemblage.GetManifestResourceStream(ressource)
            ?? throw new InvalidOperationException($"Ressource introuvable : {ressource}.");
        using var lecteur = new StreamReader(flux, Encoding.UTF8);
        return lecteur.ReadToEnd();
    }
}

// Un script de migration embarqué.
public sealed record ScriptMigration(int Numero, string Nom, string Contenu, string Empreinte);

// État du schéma : numéros des scripts manquants et des scripts modifiés après leur application.
public sealed record EtatSchema(IReadOnlyList<int> Manquants, IReadOnlyList<int> Modifies)
{
    public bool AJour => Manquants.Count == 0 && Modifies.Count == 0;
}
