using System.Reflection;
using ArchUnitNET.xUnitV3;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.ArchitectureTests;

// Conventions qui protègent la sécurité et la cohérence : emplacement des contextes EF et des gestionnaires,
// domaine encapsulé, messages porteurs de l'utilisateur, migrations numérotées sans trou.
public sealed class ConventionsTests
{
    private static readonly ArchUnitNET.Domain.Architecture Architecture = new ArchUnitNET.Loader.ArchLoader().LoadAssemblies([.. Solution.Assemblages]).Build();

    [Fact]
    public void Les_types_du_domaine_ne_dependent_pas_des_couches_superieures()
    {
        foreach (var module in Solution.Modules)
        {
            ArchUnitNET.Fluent.ArchRuleDefinition.Types().That().ResideInAssembly(Solution.Couche(module, "Domain"))
                .Should().NotDependOnAny(ArchUnitNET.Fluent.ArchRuleDefinition.Types().That().ResideInAssembly(Solution.Couche(module, "Application"))
                    .Or().ResideInAssembly(Solution.Couche(module, "Infrastructure")))
                .Check(Architecture);
        }
    }

    [Fact]
    public void Les_contextes_EF_sont_dans_la_persistance_de_l_infrastructure()
    {
        var contextes = TypesDe(Solution.Assemblages).Where(t => t.IsSubclassOf(typeof(DbContext)) && !t.IsAbstract).ToList();
        contextes.ShouldNotBeEmpty();
        contextes.ShouldAllBe(t => t.Namespace!.EndsWith(".Infrastructure.Persistance", StringComparison.Ordinal));
    }

    [Fact]
    public void Les_gestionnaires_de_messages_sont_dans_la_messagerie_de_l_infrastructure()
    {
        var gestionnaires = TypesDe(Solution.Assemblages).Where(t => t.Name.StartsWith("Gestionnaire", StringComparison.Ordinal)).ToList();
        gestionnaires.ShouldNotBeEmpty();
        gestionnaires.ShouldAllBe(t => t.Namespace!.EndsWith(".Infrastructure.Messagerie", StringComparison.Ordinal));
    }

    [Fact]
    public void Chaque_message_traite_designe_son_utilisateur_ou_se_declare_systeme()
    {
        var messages = TypesDe(Solution.Assemblages)
            .Where(t => t.Name.StartsWith("Gestionnaire", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.Name is "Handle" or "HandleAsync")
            .Select(m => m.GetParameters()[0].ParameterType)
            .Distinct()
            .ToList();
        messages.ShouldNotBeEmpty();

        foreach (var message in messages)
        {
            var utilisateur = typeof(IMessageUtilisateur).IsAssignableFrom(message);
            var systeme = message.GetCustomAttribute<MessageSystemeAttribute>() is not null;
            (utilisateur ^ systeme).ShouldBeTrue($"{message.Name} doit être soit IMessageUtilisateur, soit [MessageSysteme].");
            var assemblage = message.Assembly.GetName().Name!;
            (assemblage.EndsWith(".Contracts", StringComparison.Ordinal) || assemblage.EndsWith(".Application", StringComparison.Ordinal))
                .ShouldBeTrue($"{message.Name} doit être un contrat de module, ou un message interne de sa couche application.");
        }
    }

    [Fact]
    public void Le_domaine_ne_s_ecrit_que_par_ses_methodes()
    {
        var mutables = Solution.Modules
            .SelectMany(m => Solution.Couche(m, "Domain").GetExportedTypes())
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.SetMethod is { IsPublic: true } && !p.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Any(c => c.FullName == "System.Runtime.CompilerServices.IsExternalInit"))
                .Select(p => $"{t.Name}.{p.Name}"))
            .ToList();
        mutables.ShouldBeEmpty();
    }

    [Fact]
    public void Les_migrations_sont_numerotees_sans_trou_a_partir_du_MPD()
    {
        var numeros = WalletFlow.Database.Migrateur.Scripts.Select(s => s.Numero).ToList();
        numeros.ShouldBe(Enumerable.Range(1, numeros.Count).ToList());
        WalletFlow.Database.Migrateur.Scripts[0].Nom.ShouldBe("001_schema_initial.sql");
    }

    [Fact]
    public void Le_controle_de_sante_attend_la_derniere_migration_de_l_outil() =>
        WalletFlow.Api.Socle.ControleBase.VersionSchema.ShouldBe(WalletFlow.Database.Migrateur.Scripts[^1].Numero);

    [Theory]
    [InlineData("Migrations.01_court.sql")]
    [InlineData("Migrations.abc_lettres.sql")]
    [InlineData("Migrations.000_zero.sql")]
    [InlineData("Migrations.004sans_souligne.sql")]
    public void Un_nom_de_script_mal_forme_est_refuse_avec_un_message_clair(string nom)
    {
        var erreur = Should.Throw<InvalidOperationException>(() => WalletFlow.Database.Migrateur.Construire(
            [new("Migrations.001_schema.sql", "SELECT 1;"), new(nom, "SELECT 2;")]));
        erreur.Message.ShouldContain(nom);
    }

    [Fact]
    public void Deux_scripts_au_meme_numero_ou_un_trou_sont_refuses()
    {
        Should.Throw<InvalidOperationException>(() => WalletFlow.Database.Migrateur.Construire(
            [new("Migrations.001_a.sql", "SELECT 1;"), new("Migrations.001_b.sql", "SELECT 2;")]));
        Should.Throw<InvalidOperationException>(() => WalletFlow.Database.Migrateur.Construire(
            [new("Migrations.001_a.sql", "SELECT 1;"), new("Migrations.003_c.sql", "SELECT 3;")]));
    }

    // Types écrits pour la solution, sans le code des gestionnaires généré par Wolverine.
    private static IEnumerable<Type> TypesDe(IEnumerable<Assembly> assemblages) =>
        assemblages.SelectMany(a => a.GetTypes()).Where(t => t.GetCustomAttribute<System.CodeDom.Compiler.GeneratedCodeAttribute>() is null);
}
