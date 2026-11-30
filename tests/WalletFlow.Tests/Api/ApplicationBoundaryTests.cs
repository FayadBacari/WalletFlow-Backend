using WalletFlow.Application.Persistence;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Tests.Api;

// Vérifie la frontière entre l'Application et l'API (inspection du 22 novembre 2026) : les résultats et les vues des cas
// d'utilisation ne portent que des valeurs, jamais une entité du Domain. Une entité emporterait ce que l'API ne doit pas voir,
// comme l'identifiant d'une session chez le prestataire bancaire, et l'API pourrait la changer sans passer par ses règles.
public class ApplicationBoundaryTests
{
    // Vrai si ce type est une entité du Domain, ou une liste d'entités.
    private static bool IsDomainEntity(Type type)
    {
        if (type.IsGenericType)
        {
            return type.GetGenericArguments().Any(IsDomainEntity);
        }

        return type.Assembly == typeof(User).Assembly && type.IsClass && !type.IsAbstract && type.GetProperty("Id")?.PropertyType == typeof(Guid);
    }

    [Fact]
    public void ResultsAndViewsCarryNoDomainEntity()
    {
        var carriers = typeof(DatabaseChangesSavingService).Assembly.GetTypes()
            .Where(type => type.IsPublic || type.IsNestedPublic)
            .Where(type => type.Name.EndsWith("View", StringComparison.Ordinal)
                || type.Name.EndsWith("Result", StringComparison.Ordinal)
                || type.DeclaringType?.Name.EndsWith("Result", StringComparison.Ordinal) == true)
            .ToList();

        Assert.True(carriers.Count > 50);
        Assert.All(carriers, carrier => Assert.All(
            carrier.GetProperties(),
            property => Assert.False(IsDomainEntity(property.PropertyType), carrier.Name + "." + property.Name + " porte une entité du Domain.")));
    }
}
