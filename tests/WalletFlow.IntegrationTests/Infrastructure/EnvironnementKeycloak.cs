using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using MimeKit;

namespace WalletFlow.IntegrationTests.Infrastructure;

// Keycloak réel auquel l'API est branchée : adresse du realm et secret du client de service.
public sealed record KeycloakReel(string Autorite, string SecretAdministration);

// L'API branchée sur un vrai Keycloak, avec sa propre base, et un capteur pour les e-mails qu'il envoie.
// Réglages : WALLETFLOW_TESTS_KEYCLOAK (adresse de Keycloak), KC_ADMIN_CLIENT_SECRET et KC_SMTP_PORT (1025 par
// défaut), comme à l'import du realm. Sans adresse, rien ne démarre : les tests sont ignorés
// (keycloak/tester-comptes.sh les lance et refuse qu'ils soient ignorés).
public sealed partial class EnvironnementKeycloak : IAsyncLifetime
{
    private CapteurCourriels? _courriels;
    private EnvironnementTests? _tests;
    private KeycloakReel? _keycloak;

    // Vrai si l'adresse d'un Keycloak est donnée.
    public static bool Disponible => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WALLETFLOW_TESTS_KEYCLOAK"));

    public EnvironnementTests Tests => _tests ?? throw new InvalidOperationException("Aucun Keycloak donné.");

    public KeycloakReel Keycloak => _keycloak ?? throw new InvalidOperationException("Aucun Keycloak donné.");

    public CapteurCourriels Courriels => _courriels ?? throw new InvalidOperationException("Aucun Keycloak donné.");

    // Démarre le capteur et l'API, si un Keycloak est donné.
    public async ValueTask InitializeAsync()
    {
        if (!Disponible)
        {
            return;
        }

        var adresse = Environment.GetEnvironmentVariable("WALLETFLOW_TESTS_KEYCLOAK")!.TrimEnd('/');
        var secret = Environment.GetEnvironmentVariable("KC_ADMIN_CLIENT_SECRET")
            ?? throw new InvalidOperationException("KC_ADMIN_CLIENT_SECRET est obligatoire avec WALLETFLOW_TESTS_KEYCLOAK.");
        var port = int.Parse(Environment.GetEnvironmentVariable("KC_SMTP_PORT") ?? "1025", CultureInfo.InvariantCulture);
        _keycloak = new KeycloakReel(adresse + "/realms/walletflow", secret);
        _courriels = new CapteurCourriels(port);
        _tests = new EnvironnementTests(_keycloak);
        await _tests.InitializeAsync();
    }

    // Arrête ce qui a démarré.
    public async ValueTask DisposeAsync()
    {
        if (_tests is not null)
        {
            await _tests.DisposeAsync();
        }

        if (_courriels is not null)
        {
            await _courriels.DisposeAsync();
        }
    }

    // Téléphone neuf, sans session.
    public TelephoneSimule Telephone() => new(Keycloak.Autorite);

    // Adresse jamais utilisée.
    public static string NouvelleAdresse() => "compte-" + Guid.NewGuid().ToString("N")[..12] + "@exemple.fr";

    // Mot de passe conforme, tiré au hasard.
    public static string NouveauMotDePasse() => "Phrase-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8));

    // Demande l'inscription d'une adresse et renvoie le lien de confirmation reçu par e-mail.
    public async Task<Uri> DemanderInscriptionAsync(TelephoneSimule telephone, string adresse)
    {
        await telephone.RemplirAsync(await telephone.OuvrirAsync(inscription: true), ("email", adresse));
        await Outils.AttendreAsync(() => Task.FromResult(Courriels.Pour(adresse).Count > 0), description: "e-mail de confirmation pour " + adresse);
        return LienDe(Courriels.Pour(adresse)[^1]);
    }

    // Crée un compte de bout en bout et renvoie ses jetons.
    public async Task<JetonsKeycloak> InscrireAsync(TelephoneSimule telephone, string adresse, string motDePasse)
    {
        var page = await telephone.AllerAsync(await DemanderInscriptionAsync(telephone, adresse));
        return await telephone.EchangerAsync(await telephone.ChoisirMotDePasseAsync(page, motDePasse));
    }

    // Lien contenu dans le texte brut d'un e-mail.
    public static Uri LienDe(MimeMessage courriel) => new(Lien().Match(courriel.TextBody ?? string.Empty).Value);

    // Première adresse web d'un texte.
    [GeneratedRegex(@"https?://\S+", RegexOptions.None, 1000)]
    private static partial Regex Lien();
}
