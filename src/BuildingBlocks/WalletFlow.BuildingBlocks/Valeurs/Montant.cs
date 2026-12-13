using System.Globalization;

namespace WalletFlow.BuildingBlocks.Valeurs;

// Somme d'argent exacte dans une devise (jamais de double : numeric(19,4) en base).
public readonly record struct Montant(decimal Valeur, Devise Devise)
{
    // Valeur absolue, pour comparer des débits entre eux.
    public Montant Absolu() => this with { Valeur = Math.Abs(Valeur) };

    // Texte lisible, par exemple « 12.9900 EUR ».
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Valeur} {Devise}");
}
