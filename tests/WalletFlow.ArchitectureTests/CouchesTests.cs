using Shouldly;

namespace WalletFlow.ArchitectureTests;

// Architecture hexagonale : le domaine ne dépend de rien, l'application ne connaît que des ports,
// les modules ne communiquent que par leurs contrats (ADR 0001 et 0002).
public sealed class CouchesTests
{
    private static readonly string[] Couches = ["Domain", "Application", "Infrastructure"];

    private static readonly string[] Techniques =
    [
        "Microsoft.EntityFrameworkCore", "Npgsql", "Wolverine", "Microsoft.AspNetCore", "Microsoft.AspNetCore.Http.Abstractions",
        "System.Net.Http", "Microsoft.Extensions.Http",
    ];

    [Fact]
    public void Les_cinq_modules_sont_presents_avec_leurs_couches()
    {
        Solution.Modules.ShouldBe(["Banking", "Ledger", "Notifications", "Subscriptions", "Users"]);
        foreach (var module in Solution.Modules)
        {
            foreach (var couche in Solution.Couches.Where(c => c != "Contracts"))
            {
                Should.NotThrow(() => Solution.Couche(module, couche));
            }
        }

        // Seul un module terminal, que les autres ne lisent ni n'écoutent, peut se passer de contrats.
        Solution.Modules.Where(m => !Solution.ACouche(m, "Contracts")).ShouldBe(["Notifications"]);
    }

    [Theory]
    [MemberData(nameof(Solution.ChaqueModule), MemberType = typeof(Solution))]
    public void Le_domaine_ne_depend_que_des_blocs_communs(string module)
    {
        var domaine = Solution.Couche(module, "Domain");
        Solution.ReferencesWalletFlow(domaine).ShouldBeSubsetOf(["WalletFlow.BuildingBlocks"]);
        Solution.References(domaine).Where(r => !EstSysteme(r)).ShouldBeSubsetOf(["WalletFlow.BuildingBlocks"]);
    }

    [Theory]
    [MemberData(nameof(Solution.ChaqueModule), MemberType = typeof(Solution))]
    public void Les_contrats_ne_dependent_que_des_blocs_communs(string module)
    {
        if (!Solution.ACouche(module, "Contracts"))
        {
            return;
        }

        var contrats = Solution.Couche(module, "Contracts");
        Solution.References(contrats).Where(r => !EstSysteme(r)).ShouldBeSubsetOf(["WalletFlow.BuildingBlocks"]);
    }

    [Theory]
    [MemberData(nameof(Solution.ChaqueModule), MemberType = typeof(Solution))]
    public void L_application_ne_connait_ni_la_technique_ni_les_autres_modules(string module)
    {
        var application = Solution.Couche(module, "Application");
        var permis = new HashSet<string>(StringComparer.Ordinal)
        {
            "WalletFlow.BuildingBlocks", $"WalletFlow.{module}.Domain", $"WalletFlow.{module}.Contracts",
        };
        permis.UnionWith(Solution.Modules.Select(m => $"WalletFlow.{m}.Contracts"));

        Solution.ReferencesWalletFlow(application).ShouldBeSubsetOf(permis);
        Solution.References(application).Intersect(Techniques, StringComparer.Ordinal).ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(Solution.ChaqueModule), MemberType = typeof(Solution))]
    public void L_infrastructure_n_utilise_des_autres_modules_que_leurs_contrats(string module)
    {
        var infrastructure = Solution.Couche(module, "Infrastructure");
        var interdits = Solution.Modules
            .Where(m => !string.Equals(m, module, StringComparison.Ordinal))
            .SelectMany(m => Couches.Select(c => $"WalletFlow.{m}.{c}"));

        Solution.ReferencesWalletFlow(infrastructure).Intersect(interdits, StringComparer.Ordinal).ShouldBeEmpty();
    }

    [Fact]
    public void Les_blocs_communs_ne_connaissent_aucun_module()
    {
        foreach (var bloc in new[] { Solution.BuildingBlocks, Solution.BuildingBlocksInfrastructure })
        {
            Solution.ReferencesWalletFlow(bloc).ShouldBeSubsetOf(["WalletFlow.BuildingBlocks"]);
        }

        Solution.References(Solution.BuildingBlocks).Intersect(Techniques, StringComparer.Ordinal).ShouldBeEmpty();
    }

    // Assemblage de la bibliothèque standard.
    private static bool EstSysteme(string nom) =>
        nom.StartsWith("System", StringComparison.Ordinal) || string.Equals(nom, "netstandard", StringComparison.Ordinal) || string.Equals(nom, "mscorlib", StringComparison.Ordinal);
}
