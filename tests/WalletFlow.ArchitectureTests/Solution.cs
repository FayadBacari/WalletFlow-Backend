using System.Reflection;

namespace WalletFlow.ArchitectureTests;

// Assemblages de la solution, chargés depuis l'hôte : modules, couches et blocs communs.
public static class Solution
{
    public static readonly string[] Couches = ["Domain", "Contracts", "Application", "Infrastructure"];

    public static IReadOnlyList<Assembly> Assemblages { get; } = Charger();

    public static Assembly BuildingBlocks => Trouver("WalletFlow.BuildingBlocks");

    public static Assembly BuildingBlocksInfrastructure => Trouver("WalletFlow.BuildingBlocks.Infrastructure");

    public static IReadOnlyList<string> Modules { get; } = Assemblages
        .Select(a => a.GetName().Name!.Split('.'))
        .Where(p => p.Length == 3 && Couches.Contains(p[2], StringComparer.Ordinal) && !string.Equals(p[1], "BuildingBlocks", StringComparison.Ordinal))
        .Select(p => p[1])
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)
        .ToList();

    // Assemblage d'une couche d'un module.
    public static Assembly Couche(string module, string couche) => Trouver($"WalletFlow.{module}.{couche}");

    // Vrai si le module a cette couche.
    public static bool ACouche(string module, string couche) =>
        Assemblages.Any(a => string.Equals(a.GetName().Name, $"WalletFlow.{module}.{couche}", StringComparison.Ordinal));

    // Données de test : chaque module.
    public static TheoryData<string> ChaqueModule()
    {
        var donnees = new TheoryData<string>();
        foreach (var module in Modules)
        {
            donnees.Add(module);
        }

        return donnees;
    }

    // Noms des assemblages WalletFlow référencés par un assemblage (utilisés dans son code compilé).
    public static IReadOnlySet<string> ReferencesWalletFlow(Assembly assemblage) =>
        assemblage.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => n.StartsWith("WalletFlow.", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

    // Noms de tous les assemblages référencés.
    public static IReadOnlySet<string> References(Assembly assemblage) =>
        assemblage.GetReferencedAssemblies().Select(r => r.Name!).ToHashSet(StringComparer.Ordinal);

    // Tous les assemblages WalletFlow atteignables depuis l'API et l'outil de migration.
    private static List<Assembly> Charger()
    {
        var vus = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var file = new Queue<Assembly>([typeof(Program).Assembly, typeof(WalletFlow.Database.Migrateur).Assembly]);
        while (file.Count > 0)
        {
            var assemblage = file.Dequeue();
            if (!vus.TryAdd(assemblage.GetName().Name!, assemblage))
            {
                continue;
            }

            foreach (var reference in assemblage.GetReferencedAssemblies().Where(r => r.Name!.StartsWith("WalletFlow.", StringComparison.Ordinal)))
            {
                file.Enqueue(Assembly.Load(reference));
            }
        }

        return [.. vus.Values];
    }

    // Assemblage par nom.
    private static Assembly Trouver(string nom) =>
        Assemblages.SingleOrDefault(a => string.Equals(a.GetName().Name, nom, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"Assemblage {nom} introuvable.");
}
