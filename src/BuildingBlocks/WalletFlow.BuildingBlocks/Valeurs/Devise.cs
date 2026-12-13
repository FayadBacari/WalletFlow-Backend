using System.Diagnostics.CodeAnalysis;

namespace WalletFlow.BuildingBlocks.Valeurs;

// Code de devise ISO 4217 : trois lettres majuscules (même contrôle que la base : ^[A-Z]{3}$).
public readonly record struct Devise
{
    private Devise(string code) => Code = code;

    public string Code { get; }

    public static Devise Euro { get; } = new("EUR");

    // Crée une devise depuis un code déjà connu valide ; lève une exception sinon.
    public static Devise Depuis(string code) => TryDepuis(code, out var devise)
        ? devise
        : throw new ArgumentException($"Code de devise invalide : « {code} ».", nameof(code));

    // Crée une devise si le code a la forme ISO 4217.
    public static bool TryDepuis([NotNullWhen(true)] string? code, out Devise devise)
    {
        devise = default;
        if (code is not { Length: 3 } || !code.All(c => c is >= 'A' and <= 'Z'))
        {
            return false;
        }

        devise = new Devise(code);
        return true;
    }

    // Le code ISO.
    public override string ToString() => Code;
}
