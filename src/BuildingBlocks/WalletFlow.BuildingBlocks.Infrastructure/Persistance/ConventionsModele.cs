using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.BuildingBlocks.Infrastructure.Persistance;

// Conventions communes des modèles EF : noms de colonnes du MPD et conversions des objets valeur.
public static class ConventionsModele
{
    // Déclare les conversions des objets valeur partagés.
    public static void AppliquerConversions(this ModelConfigurationBuilder configuration)
    {
        configuration.Properties<IdUtilisateur>().HaveConversion<ConversionIdUtilisateur>();
        configuration.Properties<Devise>().HaveConversion<ConversionDevise>().HaveMaxLength(3).AreFixedLength();
    }

    // Donne à chaque colonne le nom du MPD : la propriété « FinConsentement » devient « fin_consentement ».
    public static void AppliquerNomsDeColonnes(this ModelBuilder modele)
    {
        foreach (var entite in modele.Model.GetEntityTypes())
        {
            foreach (var propriete in entite.GetProperties())
            {
                propriete.SetColumnName(EnSnakeCase(propriete.Name));
            }
        }
    }

    // Convertit un nom PascalCase en snake_case.
    public static string EnSnakeCase(string nom)
    {
        var resultat = new StringBuilder(nom.Length + 8);
        for (var i = 0; i < nom.Length; i++)
        {
            var c = nom[i];
            if (char.IsUpper(c) && i > 0)
            {
                resultat.Append('_');
            }

            resultat.Append(char.ToLowerInvariant(c));
        }

        return resultat.ToString();
    }

    private sealed class ConversionIdUtilisateur() : ValueConverter<IdUtilisateur, Guid>(
        id => id.Valeur, valeur => new IdUtilisateur(valeur));

    private sealed class ConversionDevise() : ValueConverter<Devise, string>(
        devise => devise.Code, code => Devise.Depuis(code));
}
