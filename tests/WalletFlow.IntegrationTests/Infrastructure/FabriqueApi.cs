using System.Net.Http.Headers;
using JasperFx;
using JasperFx.CodeGeneration;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using WalletFlow.Banking.Application.Ports;
using WalletFlow.Banking.Contracts;
using WalletFlow.Banking.Infrastructure.SaltEdge;
using WalletFlow.Notifications.Application.Ports;
using WalletFlow.Users.Application.Ports;
using Wolverine;

namespace WalletFlow.IntegrationTests.Infrastructure;

// L'API réelle, hébergée en mémoire, branchée sur la base de test et le faux Salt Edge.
// Seuls changent : la clé de signature des jetons (clé de test au lieu du JWKS de Keycloak), le transport
// vers Salt Edge (faux fournisseur), l'administration Keycloak et l'envoi des e-mails (enregistrés au lieu
// d'être faits). Avec un vrai Keycloak, les jetons et l'administration passent par lui, comme en production.
public sealed class FabriqueApi(EnvironnementTests environnement, KeycloakReel? keycloak = null) : WebApplicationFactory<Program>
{
    public IdentitesEnregistrees Identites { get; } = new();

    public BoiteEmails Emails { get; } = new();

    public JournalCapture JournalSecurite { get; } = new("WalletFlow.Securite");

    public JournalCapture JournalEmails { get; } = new(WalletFlow.Notifications.Infrastructure.Emails.JournalEmails.Categorie);

    // Publie un message depuis une portée neuve : le bus de messages est propre à une portée.
    public async Task PublierAsync<T>(T message)
        where T : class
    {
        await using var portee = Services.CreateAsyncScope();
        await portee.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(message);
    }

    // Traite un message sur-le-champ, depuis une portée neuve.
    public async Task InvoquerAsync<T>(T message, CancellationToken annulation)
        where T : class
    {
        await using var portee = Services.CreateAsyncScope();
        await portee.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync(message, annulation);
    }

    // Client HTTP portant le jeton d'un utilisateur.
    public HttpClient ClientPour(string jeton)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jeton);
        return client;
    }

    // Réglages de test.
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Test");

        // Comme en développement : une dépendance de portée gardée par un singleton fait échouer le démarrage.
        builder.UseDefaultServiceProvider(o =>
        {
            o.ValidateScopes = true;
            o.ValidateOnBuild = true;
        });
        builder.UseSetting("ConnectionStrings:WalletFlowApi", environnement.ChaineApi);
        builder.UseSetting("ConnectionStrings:WalletFlowSysteme", environnement.ChaineSysteme);
        builder.UseSetting("Keycloak:Autorite", keycloak?.Autorite ?? EmetteurJetons.Emetteur);
        builder.UseSetting("Keycloak:HttpsObligatoire", keycloak is null ? "true" : "false");
        builder.UseSetting("Keycloak:ClientAdministration", "walletflow-api-admin");
        builder.UseSetting("Keycloak:SecretAdministration", keycloak?.SecretAdministration ?? "secret-de-test");
        builder.UseSetting("Messagerie:ModeDurabilite", "Solo");
        builder.UseSetting("Planification:Actif", "false");
        builder.UseSetting("Emails:Hote", "smtp.walletflow.test");
        builder.UseSetting("Emails:Expediteur", "alertes@walletflow.test");
        builder.UseSetting("AllowedHosts", "localhost");
        builder.UseSetting("Proxy:Reseaux:0", "10.0.0.0/8");
        builder.UseSetting("SaltEdge:AdresseApi", "https://saltedge.test/api/v6/");
        builder.UseSetting("SaltEdge:CleCallbackPublique", environnement.SaltEdge.ClePubliquePem);
        builder.UseSetting("SaltEdge:AppId", "app-id-test");
        builder.UseSetting("SaltEdge:Secret", "secret-test");
        builder.UseSetting("SaltEdge:AdresseCallbacks", "https://api.walletflow.test/v1/salt-edge/callbacks");
        builder.UseSetting("SaltEdge:AdresseRetour", "walletflow://banque/retour");

        builder.ConfigureLogging(journaux => journaux.AddProvider(JournalSecurite).AddProvider(JournalEmails));
        builder.ConfigureTestServices(services =>
        {
            if (keycloak is null)
            {
                RemplacerKeycloak(services);
            }

            services.AddHttpClient<IFournisseurBancaire, ClientSaltEdge>().ConfigurePrimaryHttpMessageHandler(() => new TransportSaltEdge(environnement.SaltEdge));
            services.ConfigureWolverine(o => o.Discovery.IncludeType(typeof(EspionPaiements)));

            // Code pré-généré chargé quand il existe ; l'espion des tests, absent de ce code, est généré à la volée.
            services.CritterStackDefaults(defauts => defauts.Production.GeneratedCodeMode = TypeLoadMode.Auto);
            services.RemoveAll<IEnvoiEmails>();
            services.AddSingleton<IEnvoiEmails>(Emails);
        });
    }

    // Clé de test au lieu du JWKS de Keycloak, et suppressions de comptes enregistrées au lieu d'être faites.
    private void RemplacerKeycloak(IServiceCollection services)
    {
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
        {
            var configuration = new OpenIdConnectConfiguration { Issuer = EmetteurJetons.Emetteur };
            configuration.SigningKeys.Add(environnement.Jetons.Cle);
            o.Authority = null;
            o.Configuration = configuration;
            o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            o.TokenValidationParameters.ValidIssuer = EmetteurJetons.Emetteur;
            o.TokenValidationParameters.ValidAudience = EmetteurJetons.Audience;
        });
        services.RemoveAll<IAdministrationIdentites>();
        services.AddSingleton<IAdministrationIdentites>(Identites);
    }
}

// Faux fournisseur d'identité : tout compte existe jusqu'à sa suppression, qui est notée ; peut tomber en panne ou
// tarder à répondre pour un compte donné.
public sealed class IdentitesEnregistrees : IAdministrationIdentites
{
    private readonly System.Collections.Concurrent.ConcurrentBag<string> _supprimes = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _muets = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PauseFausse> _pauses = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Supprimes => _supprimes;

    // Simule une panne pour ce compte, ou y met fin.
    public void Panne(string subKeycloak, bool enPanne) => _muets[subKeycloak] = enPanne;

    // Retient la prochaine réponse pour ce compte jusqu'à la reprise.
    public PauseFausse Suspendre(string subKeycloak) => _pauses[subKeycloak] = new PauseFausse();

    // Vrai tant que le compte n'a pas été supprimé.
    public async Task<bool> CompteExisteAsync(string subKeycloak, CancellationToken annulation)
    {
        if (_pauses.TryRemove(subKeycloak, out var pause))
        {
            pause.Atteinte.TrySetResult();
            await pause.Reprise.Task.WaitAsync(annulation);
        }

        return _muets.GetValueOrDefault(subKeycloak)
            ? throw new WalletFlow.BuildingBlocks.Application.ServiceExterneIndisponibleException()
            : !_supprimes.Contains(subKeycloak, StringComparer.Ordinal);
    }

    // Note la suppression.
    public Task SupprimerCompteAsync(string subKeycloak, CancellationToken annulation)
    {
        _supprimes.Add(subKeycloak);
        return Task.CompletedTask;
    }
}

// Faux serveur d'envoi : garde les e-mails ; peut refuser les prochains envois vers une adresse pour simuler
// une panne (par adresse, pour que les tests menés en parallèle ne se gênent pas).
public sealed class BoiteEmails : IEnvoiEmails
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<EmailSortant> _envoyes = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _pannes = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _illisibles = new(StringComparer.Ordinal);

    // Les n prochains envois vers cette adresse échouent.
    public void Refuser(string destinataire, int n) => _pannes[destinataire] = n;

    // Cette adresse est illisible pour le serveur d'envoi.
    public void Illisible(string destinataire) => _illisibles[destinataire] = 0;

    // Envois tentés vers une adresse illisible.
    public int Tentatives(string destinataire) => _illisibles.TryGetValue(destinataire, out var n) ? n : 0;

    // Garde l'e-mail, ou échoue pendant une panne ou pour une adresse illisible.
    public Task EnvoyerAsync(EmailSortant email, CancellationToken annulation)
    {
        if (_illisibles.ContainsKey(email.Destinataire))
        {
            _illisibles.AddOrUpdate(email.Destinataire, 1, (_, n) => n + 1);
            throw new AdresseEmailInvalideException();
        }

        if (_pannes.AddOrUpdate(email.Destinataire, -1, (_, n) => n - 1) >= 0)
        {
            throw new IOException("Serveur d'envoi indisponible.");
        }

        _envoyes.Enqueue(email);
        return Task.CompletedTask;
    }

    // E-mails envoyés à une adresse.
    public IReadOnlyList<EmailSortant> Pour(string destinataire) => _envoyes.Where(e => string.Equals(e.Destinataire, destinataire, StringComparison.Ordinal)).ToList();
}

// Note les paquets publiés par Banking (taille, attentes) ; il a sa propre file, à côté de celle du Ledger.
public static class EspionPaiements
{
    public static System.Collections.Concurrent.ConcurrentQueue<PaiementsRecus> Recus { get; } = new();

    // Note le message.
    public static void Handle(PaiementsRecus message) => Recus.Enqueue(message);
}
