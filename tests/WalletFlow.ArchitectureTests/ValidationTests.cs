using FluentValidation;
using Shouldly;

namespace WalletFlow.ArchitectureTests;

// Corps de requête (§7) : chacun a son validateur ; un champ de type valeur y est nullable, pour qu'un champ absent
// soit refusé au lieu de prendre sa valeur par défaut ; chaque règle porte son code stable et son propre message.
public sealed class ValidationTests
{
    private static readonly Type[] Types = [.. Solution.Assemblages.SelectMany(a => a.GetTypes())];

    [Fact]
    public void Chaque_corps_de_requete_a_son_validateur()
    {
        var valides = Validateurs().Select(v => v.BaseType!.GetGenericArguments()[0]).ToHashSet();
        Requetes().ShouldNotBeEmpty();
        Requetes().Where(r => !valides.Contains(r)).Select(r => r.Name).ShouldBeEmpty();
    }

    [Fact]
    public void Un_champ_de_type_valeur_d_un_corps_de_requete_est_nullable()
    {
        var fautifs = Requetes()
            .SelectMany(r => r.GetProperties())
            .Where(p => p.PropertyType.IsValueType && Nullable.GetUnderlyingType(p.PropertyType) is null)
            .Select(p => p.DeclaringType!.Name + "." + p.Name);
        fautifs.ShouldBeEmpty();
    }

    [Fact]
    public void Chaque_regle_de_validation_porte_un_code_et_un_message_propre()
    {
        var composants = Validateurs()
            .SelectMany(t => ((IEnumerable<IValidationRule>)Activator.CreateInstance(t)!)
                .SelectMany(r => r.Components.Select(c => (Nom: t.Name + "." + r.PropertyName + " " + c.Validator.Name, Composant: c))))
            .ToList();
        composants.ShouldNotBeEmpty();
        composants.Where(x => string.IsNullOrEmpty(x.Composant.ErrorCode)).Select(x => x.Nom).ShouldBeEmpty();
        composants.Where(x => x.Composant.GetUnformattedErrorMessage().Contains('{', StringComparison.Ordinal)).Select(x => x.Nom).ShouldBeEmpty();
    }

    // Corps de requête des couches Application.
    private static IEnumerable<Type> Requetes() =>
        Types.Where(t => t.Assembly.GetName().Name!.EndsWith(".Application", StringComparison.Ordinal)
            && t.Name.EndsWith("Requete", StringComparison.Ordinal) && !t.IsAbstract);

    // Validateurs de la solution.
    private static IEnumerable<Type> Validateurs() =>
        Types.Where(t => !t.IsAbstract && t.BaseType is { IsGenericType: true } b && b.GetGenericTypeDefinition() == typeof(AbstractValidator<>));
}
