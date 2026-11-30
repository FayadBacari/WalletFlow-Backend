using System.Reflection;
using WalletFlow.Application.Persistence;
using WalletFlow.Infrastructure.Persistence;

namespace WalletFlow.Tests.Api;

// Vérifie qu'aucun service de l'API, de l'Application ou de l'Infrastructure ne reçoit plus de 8 dépendances : au-delà, il fait
// trop de choses à la fois, et ses dépendances qui vont ensemble doivent former un outil à part (inspection du 22 novembre 2026).
public class ConstructorSizeTests
{
    private const int MaximumDependencies = 8;

    // Vrai si ce paramètre est une dépendance donnée par l'injection : un service ou un réglage, jamais une valeur.
    private static bool IsDependency(ParameterInfo parameter)
    {
        var type = parameter.ParameterType;

        return !type.IsValueType && type != typeof(string) && !type.IsArray && !type.IsGenericType;
    }

    [Fact]
    public void NoServiceReceivesMoreThanEightDependencies()
    {
        var assemblies = new[] { typeof(Program).Assembly, typeof(DatabaseChangesSavingService).Assembly, typeof(WalletFlowDatabaseContext).Assembly };
        var services = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsClass && !type.IsAbstract && type.Namespace?.StartsWith("WalletFlow", StringComparison.Ordinal) == true)
            .SelectMany(type => type.GetConstructors().Select(constructor => (type, constructor)))
            .Where(entry => entry.constructor.GetParameters().Length > 0 && entry.constructor.GetParameters().All(IsDependency))
            .ToList();

        Assert.True(services.Count > 100);
        Assert.All(services, entry => Assert.True(
            entry.constructor.GetParameters().Length <= MaximumDependencies,
            entry.type.Name + " reçoit " + entry.constructor.GetParameters().Length + " dépendances."));
    }
}
