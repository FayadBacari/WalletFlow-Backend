using Npgsql;
using WalletFlow.Database;

// Outil de migration du schéma (ADR 0006).
// Usage : WalletFlow.Database [appliquer|verifier]
// La chaîne de connexion vient de la variable WALLETFLOW_MIGRATIONS_CONNEXION (rôle capable de créer les rôles
// et les schémas), jamais d'un argument visible dans la liste des processus.
// « verifier » ne crée ni ne modifie rien : code 0 si le schéma est à jour, 1 sinon.
var connexion = Environment.GetEnvironmentVariable("WALLETFLOW_MIGRATIONS_CONNEXION");
if (string.IsNullOrWhiteSpace(connexion))
{
    await Console.Error.WriteLineAsync("Variable WALLETFLOW_MIGRATIONS_CONNEXION absente.");
    return 2;
}

var commande = args.Length > 0 ? args[0] : "appliquer";
await using var source = NpgsqlDataSource.Create(connexion);
var migrateur = new Migrateur(source, Console.Out);
switch (commande)
{
    case "appliquer":
        var nombre = await migrateur.AppliquerAsync(CancellationToken.None);
        Console.WriteLine($"{nombre} script(s) appliqué(s).");
        return 0;
    case "verifier":
        var etat = await migrateur.VerifierAsync(CancellationToken.None);
        if (etat.AJour)
        {
            Console.WriteLine("Schéma à jour.");
            return 0;
        }

        if (etat.Manquants.Count > 0)
        {
            Console.WriteLine($"Scripts manquants : {string.Join(", ", etat.Manquants)}");
        }

        if (etat.Modifies.Count > 0)
        {
            Console.WriteLine($"Scripts modifiés après leur application : {string.Join(", ", etat.Modifies)}");
        }

        return 1;
    default:
        await Console.Error.WriteLineAsync($"Commande inconnue : {commande}.");
        return 2;
}
