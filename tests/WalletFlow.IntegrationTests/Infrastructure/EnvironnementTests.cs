using System.Security.Cryptography;
using Npgsql;
using WalletFlow.Database;

[assembly: AssemblyFixture(typeof(WalletFlow.IntegrationTests.Infrastructure.EnvironnementTests))]

namespace WalletFlow.IntegrationTests.Infrastructure;

// Environnement partagé par tous les tests d'intégration : une base PostgreSQL 18 neuve, créée pour
// l'exécution et migrée par l'outil de production, un faux Salt Edge et l'API en mémoire.
// La base de maintenance vient de WALLETFLOW_TESTS_PG (par défaut : PostgreSQL local, utilisateur courant).
public sealed class EnvironnementTests : IAsyncLifetime
{
    // Les rôles sont communs à toutes les bases du serveur : un seul mot de passe pour tous les environnements.
    private static readonly string MotDePasseRoles = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private readonly KeycloakReel? _keycloak;

    // Environnement habituel : jetons signés par une clé de test.
    public EnvironnementTests()
    {
    }

    // Environnement branché sur un vrai Keycloak.
    internal EnvironnementTests(KeycloakReel keycloak) => _keycloak = keycloak;

    public string Base { get; } = "walletflow_it_" + Guid.NewGuid().ToString("N")[..12];

    public EmetteurJetons Jetons { get; } = new();

    public FauxSaltEdge SaltEdge { get; } = new();

    public FabriqueApi Api { get; private set; } = null!;

    // Chaîne de connexion superutilisateur sur la base de test (rôles endossables, aucune RLS).
    public string ChaineSuper => Chaine(null, null);

    // Chaîne de connexion du rôle de l'application.
    public string ChaineApi => Chaine("walletflow_api", MotDePasseRoles);

    // Chaîne de connexion du rôle des traitements système.
    public string ChaineSysteme => Chaine("walletflow_systeme", MotDePasseRoles);

    // Crée et migre la base, démarre le faux Salt Edge et l'API.
    public async ValueTask InitializeAsync()
    {
        await using (var maintenance = NpgsqlDataSource.Create(ChaineMaintenance()))
        {
            await using var creation = maintenance.CreateCommand($"CREATE DATABASE \"{Base}\"");
            await creation.ExecuteNonQueryAsync();
        }

        await using (var source = NpgsqlDataSource.Create(ChaineSuper))
        {
            await new Migrateur(source, TextWriter.Null).AppliquerAsync(CancellationToken.None);
            await using var roles = source.CreateCommand(
                $"ALTER ROLE walletflow_api WITH LOGIN PASSWORD '{MotDePasseRoles}'; ALTER ROLE walletflow_systeme WITH LOGIN PASSWORD '{MotDePasseRoles}';");
            await roles.ExecuteNonQueryAsync();
        }

        // Program.cs passe par l'outil de commandes de Wolverine : il doit démarrer l'hôte que la fabrique attend.
        JasperFx.CommandLine.JasperFxEnvironment.AutoStartHost = true;
        Api = new FabriqueApi(this, _keycloak);
        _ = Api.Server;
    }

    // Arrête tout et supprime la base.
    public async ValueTask DisposeAsync()
    {
        await Api.DisposeAsync();
        SaltEdge.Dispose();
        NpgsqlConnection.ClearAllPools();
        await using var maintenance = NpgsqlDataSource.Create(ChaineMaintenance());
        await using var suppression = maintenance.CreateCommand($"DROP DATABASE IF EXISTS \"{Base}\" WITH (FORCE)");
        await suppression.ExecuteNonQueryAsync();
    }

    // Chaîne de la base de maintenance.
    private static string ChaineMaintenance() =>
        Environment.GetEnvironmentVariable("WALLETFLOW_TESTS_PG")
        ?? $"Host=localhost;Database=postgres;Username={Environment.UserName}";

    // Chaîne vers la base de test, avec un rôle donné ou le superutilisateur de maintenance.
    private string Chaine(string? role, string? motDePasse)
    {
        var constructeur = new NpgsqlConnectionStringBuilder(ChaineMaintenance()) { Database = Base };
        if (role is not null)
        {
            constructeur.Username = role;
            constructeur.Password = motDePasse;
        }

        return constructeur.ConnectionString;
    }
}
