using System.Diagnostics.CodeAnalysis;
using JasperFx;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using WalletFlow.Database;
using WalletFlow.IntegrationTests.Infrastructure;
using Weasel.Core;
using Weasel.Core.Migrations;
using Weasel.Postgresql;
using Wolverine.Runtime;

namespace WalletFlow.IntegrationTests.Schema;

// ADR 0006 : les tests SQL du MPD passent sur la base migrée par l'outil, et chaque modèle EF Core
// correspond au schéma réel (tables, colonnes, types, nullabilité).
public sealed class SchemaTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    [Fact]
    public async Task L_API_ne_se_dit_prete_que_si_le_schema_a_recu_la_derniere_migration()
    {
        using (var anonyme = environnement.Api.CreateClient())
        using (var pret = await anonyme.GetAsync(new Uri("/sante/pret", UriKind.Relative), _annulation))
        {
            pret.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK);
        }

        var nom = "walletflow_it_sante_" + Guid.NewGuid().ToString("N")[..10];
        var maintenance = new NpgsqlConnectionStringBuilder(environnement.ChaineSuper) { Database = "postgres" }.ConnectionString;
        await using (var source = NpgsqlDataSource.Create(maintenance))
        {
            await using var creation = source.CreateCommand($"CREATE DATABASE \"{nom}\"");
            await creation.ExecuteNonQueryAsync(_annulation);
        }

        try
        {
            var chaine = new NpgsqlConnectionStringBuilder(environnement.ChaineSuper) { Database = nom }.ConnectionString;
            await using var source = NpgsqlDataSource.Create(chaine);
            await new Migrateur(source, TextWriter.Null).AppliquerAsync(_annulation);
            await using var donnees = new WalletFlow.BuildingBlocks.Infrastructure.Persistance.SourceDonneesApi(NpgsqlDataSource.Create(chaine));
            var controle = new WalletFlow.Api.Socle.ControleBase(donnees);
            (await controle.CheckHealthAsync(new(), _annulation)).Status.ShouldBe(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy);

            await using (var retrait = source.CreateCommand("DELETE FROM migration.journal WHERE numero = (SELECT max(numero) FROM migration.journal)"))
            {
                await retrait.ExecuteNonQueryAsync(_annulation);
            }

            (await controle.CheckHealthAsync(new(), _annulation)).Status.ShouldBe(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var source = NpgsqlDataSource.Create(maintenance);
            await using var suppression = source.CreateCommand($"DROP DATABASE IF EXISTS \"{nom}\" WITH (FORCE)");
            await suppression.ExecuteNonQueryAsync(_annulation);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA2100", Justification = "Le SQL exécuté est le fichier versionné Docs/merise/mpd-tests.sql, jamais une entrée.")]
    public async Task Les_tests_du_MPD_passent_sur_une_base_neuve_migree_par_l_outil()
    {
        // Base à part : les tests SQL supposent une base vide, sans les utilisateurs des autres tests.
        var nom = "walletflow_it_mpd_" + Guid.NewGuid().ToString("N")[..10];
        var maintenance = new NpgsqlConnectionStringBuilder(environnement.ChaineSuper) { Database = "postgres" }.ConnectionString;
        await using (var source = NpgsqlDataSource.Create(maintenance))
        {
            await using var creation = source.CreateCommand($"CREATE DATABASE \"{nom}\"");
            await creation.ExecuteNonQueryAsync(_annulation);
        }

        try
        {
            var chaine = new NpgsqlConnectionStringBuilder(environnement.ChaineSuper) { Database = nom }.ConnectionString;
            await using (var source = NpgsqlDataSource.Create(chaine))
            {
                await new Migrateur(source, TextWriter.Null).AppliquerAsync(_annulation);
            }

            var script = await File.ReadAllTextAsync(Path.Combine(Outils.DossierDepot(), "Docs", "merise", "mpd-tests.sql"), _annulation);
            var notices = new List<string>();
            await using var connexion = new NpgsqlConnection(chaine);
            connexion.Notice += (_, e) => notices.Add(e.Notice.MessageText);
            await connexion.OpenAsync(_annulation);
            await using (var commande = new NpgsqlCommand(script, connexion))
            {
                await commande.ExecuteNonQueryAsync(_annulation);
            }

            notices.ShouldContain("MPD : 88 tests réussis sur 88");
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var source = NpgsqlDataSource.Create(maintenance);
            await using var suppression = source.CreateCommand($"DROP DATABASE IF EXISTS \"{nom}\" WITH (FORCE)");
            await suppression.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Les_migrations_sont_toutes_appliquees_et_la_premiere_est_le_MPD()
    {
        await using var source = NpgsqlDataSource.Create(environnement.ChaineSuper);
        var etat = await new Migrateur(source, TextWriter.Null).VerifierAsync(_annulation);
        etat.Manquants.ShouldBeEmpty();
        etat.Modifies.ShouldBeEmpty();
        var mpd = await File.ReadAllTextAsync(Path.Combine(Outils.DossierDepot(), "Docs", "merise", "mpd.sql"), _annulation);
        Migrateur.Scripts[0].Contenu.ShouldBe(mpd.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Les_tables_de_Wolverine_sont_celles_qu_attendent_sa_version_et_sa_configuration()
    {
        var stockage = environnement.Api.Services.GetRequiredService<IWolverineRuntime>().Storage;
        var schema = stockage.ShouldBeAssignableTo<IDatabase>();

        var migration = await schema.CreateMigrationAsync(_annulation);

        using var ecart = new StringWriter();
        if (migration.Difference != SchemaPatchDifference.None)
        {
            migration.WriteAllUpdates(ecart, new PostgresqlMigrator(), AutoCreate.CreateOrUpdate);
        }

        migration.Difference.ShouldBe(SchemaPatchDifference.None, ecart.ToString());
    }

    [Fact]
    public async Task Chaque_modele_EF_correspond_au_schema_reel()
    {
        await using var portee = environnement.Api.Services.CreateAsyncScope();
        var ecarts = new List<string>();
        var contextes = typeof(Program).Assembly.GetReferencedAssemblies()
            .Where(a => a.Name!.StartsWith("WalletFlow.", StringComparison.Ordinal) && a.Name.EndsWith(".Infrastructure", StringComparison.Ordinal))
            .SelectMany(a => System.Reflection.Assembly.Load(a).GetTypes())
            .Where(t => t.IsSubclassOf(typeof(DbContext)) && !t.IsAbstract)
            .ToList();
        contextes.ShouldNotBeEmpty();

        await using var source = NpgsqlDataSource.Create(environnement.ChaineSuper);
        foreach (var type in contextes)
        {
            var contexte = (DbContext)portee.ServiceProvider.GetRequiredService(type);
            foreach (var entite in contexte.Model.GetEntityTypes())
            {
                var table = entite.GetTableName()!;
                var schema = entite.GetSchema()!;
                var colonnes = await LireColonnesAsync(source, schema, table, _annulation);
                colonnes.ShouldNotBeEmpty($"table {schema}.{table} absente");
                var identifiant = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, schema);
                foreach (var propriete in entite.GetProperties())
                {
                    var nom = propriete.GetColumnName(identifiant)!;
                    if (!colonnes.TryGetValue(nom, out var colonne))
                    {
                        ecarts.Add($"{schema}.{table}.{nom} : colonne absente de la base");
                        continue;
                    }

                    var typeEf = propriete.GetColumnType(identifiant);
                    if (!string.Equals(typeEf, colonne.Type, StringComparison.Ordinal))
                    {
                        ecarts.Add($"{schema}.{table}.{nom} : type EF {typeEf}, type base {colonne.Type}");
                    }

                    if (propriete.IsNullable != colonne.Nullable)
                    {
                        ecarts.Add($"{schema}.{table}.{nom} : nullabilité EF {propriete.IsNullable}, base {colonne.Nullable}");
                    }
                }

                var mappees = entite.GetProperties().Select(p => p.GetColumnName(identifiant)).ToHashSet(StringComparer.Ordinal);
                foreach (var (nom, colonne) in colonnes.Where(c => !c.Value.Nullable && !c.Value.ADefaut && !mappees.Contains(c.Key)))
                {
                    ecarts.Add($"{schema}.{table}.{nom} : colonne obligatoire non mappée ({colonne.Type})");
                }
            }
        }

        ecarts.ShouldBeEmpty(string.Join(Environment.NewLine, ecarts));
    }

    // Colonnes d'une table : type normalisé, nullabilité, présence d'une valeur par défaut.
    private static async Task<Dictionary<string, (string Type, bool Nullable, bool ADefaut)>> LireColonnesAsync(NpgsqlDataSource source, string schema, string table, CancellationToken annulation)
    {
        await using var commande = source.CreateCommand(
            """
            SELECT column_name, pg_catalog.format_type(a.atttypid, a.atttypmod), c.is_nullable = 'YES', c.column_default IS NOT NULL
            FROM information_schema.columns AS c
            JOIN pg_catalog.pg_attribute AS a
              ON a.attrelid = (pg_catalog.quote_ident(c.table_schema) || '.' || pg_catalog.quote_ident(c.table_name))::regclass
             AND a.attname = c.column_name
            WHERE c.table_schema = $1 AND c.table_name = $2
            """);
        commande.Parameters.AddWithValue(schema);
        commande.Parameters.AddWithValue(table);
        var colonnes = new Dictionary<string, (string, bool, bool)>(StringComparer.Ordinal);
        await using var lecteur = await commande.ExecuteReaderAsync(annulation);
        while (await lecteur.ReadAsync(annulation))
        {
            colonnes[lecteur.GetString(0)] = (lecteur.GetString(1), lecteur.GetBoolean(2), lecteur.GetBoolean(3));
        }

        return colonnes;
    }
}
