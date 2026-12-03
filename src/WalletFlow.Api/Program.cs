using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Authorization;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Filters;
using WalletFlow.Api.Middlewares;
using WalletFlow.Application.Configuration;
using WalletFlow.Application.Emails;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Infrastructure;
using WalletFlow.Infrastructure.Emails;
using WalletFlow.Infrastructure.Persistence;

// La sonde de santé de l'image Docker (voir HealthProbe) : elle interroge l'API qui tourne, sans en démarrer une autre.
if (args.Contains(HealthProbe.Argument))
{
    return await HealthProbe.RunAsync(new ConfigurationBuilder().AddEnvironmentVariables().Build());
}

// Prépare l'application web de l'API WalletFlow.
var builder = WebApplication.CreateBuilder(args);

// La durée de vie des services est vérifiée dès le démarrage, dans tous les environnements. Un service gardé pour toute l'API
// qui recevrait un service d'une seule requête garderait l'accès à la base de la première requête, fermé juste après : l'API
// refuse donc de démarrer. Hors du développement, ASP.NET Core ne fait pas cette vérification de lui-même.
builder.Host.UseDefaultServiceProvider(options =>
{
    options.ValidateScopes = true;
    options.ValidateOnBuild = true;
});

// La chaîne de connexion vient des secrets (user-secrets en développement, variables
// d'environnement en production), jamais du code ni de Git (SS §7).
var connectionString =
    builder.Configuration.GetConnectionString("WalletFlowDatabase");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "La chaîne de connexion « WalletFlowDatabase » est absente. En développement, ajoute-la avec dotnet user-secrets.");
}

// Sans chiffrement GSS (voir DatabaseConnectionString), pour EF Core comme pour les verrous des tâches de fond.
connectionString = DatabaseConnectionString.WithoutGssEncryption(connectionString);
builder.Services.AddWalletFlowDatabase(connectionString);

// Plusieurs instances de l'API peuvent tourner sur la même base : tout ce qu'elles partagent est en base, et chaque tâche de fond
// prend son verrou dans la base avant chaque passage (voir RecurringBackgroundService).
builder.Services.AddSingleton(serviceProvider =>
    new DatabaseBackgroundTaskLocks(connectionString, serviceProvider.GetRequiredService<ILogger<DatabaseBackgroundTaskLocks>>()));
builder.Services.AddSingleton<IBackgroundTaskLocks>(serviceProvider => serviceProvider.GetRequiredService<DatabaseBackgroundTaskLocks>());

// Le journal technique s'écrit en JSON, un message par ligne, à l'heure UTC, avec ses scopes : chaque ligne porte l'identifiant
// de sa requête (TraceId, SpanId, RequestId), et l'hébergeur retrouve ensemble toutes les lignes d'une même panne. Ces
// identifiants ne partent jamais dans les réponses (voir ApiErrorConfiguration.PrepareProblem).
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
});

// L'horloge de l'application : les tests peuvent la remplacer pour vérifier les durées sans attendre.
builder.Services.AddSingleton(TimeProvider.System);

// Création des jetons des liens envoyés par e-mail (SS §2).
builder.Services.AddWalletFlowSecurityTools();

// File des e-mails préparés en arrière-plan : le temps de réponse des routes ne révèle aucun compte (SS §2).
builder.Services.AddEmailQueue();

// Texte des e-mails envoyés aux utilisateurs.
builder.Services.AddEmailTexts();

// En développement seulement, les e-mails sont écrits dans un dossier local, ignoré par Git, au lieu de partir : même avec des
// réglages SMTP, aucun vrai e-mail ne part d'un poste de développement. Ailleurs, ils partent par le serveur SMTP du prestataire,
// et aucun n'est jamais écrit sur le disque : ses liens à usage unique ouvrent un compte (SS §9). Sans réglages SMTP, l'API refuse
// donc de démarrer hors du développement (voir après la construction de l'application).
var smtpServer = SmtpConfiguration.Read(builder.Configuration);
if (builder.Environment.IsDevelopment())
{
    var emailsFolder = builder.Configuration["LocalEmailsFolder"];
    if (string.IsNullOrWhiteSpace(emailsFolder))
    {
        throw new InvalidOperationException(
            "Le réglage « LocalEmailsFolder » est absent : aucun moyen d'envoyer les e-mails n'est configuré.");
    }

    builder.Services.AddLocalFolderEmails(
        Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, emailsFolder)));
}
else if (smtpServer != null)
{
    builder.Services.AddSmtpEmails(smtpServer);
}
else
{
    builder.Services.AddEmailSenderNotConfigured();
}

// En dehors du développement, l'API ne répond qu'aux noms du site, lus dans l'en-tête Host : « * » répondrait à n'importe quel nom
// qui pointe vers le serveur. Le réglage « AllowedHosts » donne ces noms, séparés par des points-virgules. Sans lui, l'API refuse
// de démarrer.
var allowedHosts = builder.Configuration["AllowedHosts"];
if (!builder.Environment.IsDevelopment()
    && (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Split(';').Any(host => host.Trim() == "*")))
{
    throw new InvalidOperationException(
        "Le réglage « AllowedHosts » doit donner les noms du site, séparés par des points-virgules, jamais « * ».");
}

// Une requête sous un autre nom reçoit un 400 vide. La page HTML qu'ASP.NET Core écrit par défaut serait la seule réponse de
// l'API hors JSON, et partirait sans les en-têtes de sécurité : le filtre des noms passe avant eux.
builder.Services.Configure<HostFilteringOptions>(options => options.IncludeFailureMessage = false);

// Adresse publique du site, qui sert à construire les liens envoyés par e-mail (SS §9).
builder.Services.AddSingleton(
    new PublicWebsiteSettings(builder.Configuration["PublicWebsiteAddress"]));

// Le prestataire bancaire Enable Banking : l'identifiant de l'application et le chemin de sa clé privée viennent des secrets
// (user-secrets en développement, variables d'environnement en production), jamais du code ni de Git (SS §7).
// En production, l'API refuse de démarrer sans eux. En développement, les routes des banques répondent 503 en attendant.
var bankProviderSettings = BankProviderSettings.Read(builder.Configuration);
if (bankProviderSettings != null)
{
    if (!File.Exists(bankProviderSettings.PrivateKeyPath))
    {
        throw new InvalidOperationException(
            "La clé privée d'Enable Banking est introuvable au chemin donné par « " + BankProviderSettings.PrivateKeyPathSetting + " ».");
    }

    builder.Services.AddEnableBanking(bankProviderSettings.ApplicationId, File.ReadAllText(bankProviderSettings.PrivateKeyPath));
}
else if (builder.Environment.IsDevelopment())
{
    builder.Services.AddBankProviderNotConfigured();
}
else
{
    throw new InvalidOperationException(
        "Le réglage « " + BankProviderSettings.ApplicationIdSetting + " » ou « " + BankProviderSettings.PrivateKeyPathSetting
        + " » manque : la connexion bancaire n'est pas configurée.");
}

// Cas d'utilisation de la couche Application, avec leurs outils communs, rangés par domaine (voir ApplicationServicesRegistration).
builder.Services.AddWalletFlowUseCases();

// Tâches de fond : nettoyages quotidiens, file d'e-mails, soldes, suggestions, alertes, suppression des comptes et rechiffrement
// des secrets de double authentification (voir ApplicationServicesRegistration).
builder.Services.AddWalletFlowBackgroundTasks();

// Limites de débit des points d'entrée sensibles (SS §6).
builder.Services.AddWalletFlowRateLimiting();

// L'adresse du client derrière un proxy inverse : lue seulement depuis un proxy déclaré (SS §6).
var reverseProxy = ReverseProxyConfiguration.Read(builder.Configuration);
builder.Services.Configure<ForwardedHeadersOptions>(reverseProxy.Apply);

// L'utilisateur n'est reconnu que par un jeton de Keycloak (SS §3) : l'API n'a ni cookie ni session. Sans « Keycloak:Issuer »,
// tout jeton est refusé, et seules les routes publiques répondent (voir WalletFlowAuthentication).
var keycloakSettings = KeycloakSettings.Read(builder.Configuration, builder.Environment.IsDevelopment());
builder.Services.AddWalletFlowAuthentication(keycloakSettings);

// L'API d'administration de Keycloak, avec le compte de service de l'API : effacement, sessions, blocage, double
// authentification et comptes non confirmés (GR Suppression, GR Admin). Sans son secret, chaque appel est refusé.
if (keycloakSettings?.AdminClientSecret != null)
{
    builder.Services.AddKeycloakAccounts(keycloakSettings.Issuer, keycloakSettings.AdminClientId, keycloakSettings.AdminClientSecret);
}
else
{
    builder.Services.AddKeycloakAccountsNotConfigured();
}
builder.Services.AddAuthorization();

// Points de santé pour l'hébergeur : l'API tourne, et la base répond (SS §11). Avec « HealthPort », ils ne répondent que sur ce
// port, que le proxy ne publie pas (voir HealthPortMiddleware).
builder.Services.AddWalletFlowHealthChecks();
var healthPort = HealthConfiguration.ReadHealthPort(builder.Configuration);

// Les contrôleurs reçoivent les requêtes HTTP et appellent la couche Application.
// Une requête refusée reçoit toujours le même format d'erreur, sans aucun nom interne du code (SS §10).
builder.Services
    .AddControllers(options =>
    {
        // Toute route demande un jeton de Keycloak, même si on oublie de le demander : une route publique doit le dire avec
        // [AllowAnonymous] (SS §4).
        // Chaque contrôleur le redit aussi, avec [Authorize] ou [AllowAnonymous] : CodeQL ne voit pas cette règle commune.
        // Un compte Keycloak sans profil n'atteint que la création du profil (voir ProfileRequiredFilter), et sans installation
        // enregistrée, que l'enregistrement de son installation (voir InstallationRequiredFilter).
        options.Filters.Add(new AuthorizeFilter());
        options.Filters.Add<ProfileRequiredFilter>(ProfileRequiredFilter.OrderOfProfileCheck);
        options.Filters.Add<InstallationRequiredFilter>(InstallationRequiredFilter.OrderAfterProfileCheck);

        // Une panne de Keycloak répond « service indisponible » (503), jamais comme une panne de l'API.
        options.Filters.Add<KeycloakUnavailableExceptionFilter>();

        // Une valeur illisible dans l'adresse, comme « amountInCents=abc », reçoit un message en français
        // qui ne recopie jamais ce que le visiteur a écrit (SS §10).
        ApiErrorConfiguration.TranslateBindingMessages(options.ModelBindingMessageProvider);
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = ApiErrorConfiguration.CreateRefusedRequestAnswer;
    })
    .AddJsonOptions(options =>
    {
        options.AllowInputFormatterExceptionMessages = false;

        // Un montant s'écrit comme un nombre JSON, jamais comme un texte (SS §5) : ASP.NET Core accepte « "3000" » par défaut.
        options.JsonSerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    });

// Décrit l'API au format OpenAPI (publié seulement en développement) : chaque route, avec toutes ses réponses.
// La description lit les réglages JSON généraux d'ASP.NET Core, et non ceux des contrôleurs : ils refusent aussi un nombre
// écrit comme un texte, sinon elle annoncerait que « "3000" » est accepté.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.AddOpenApi(OpenApiConfiguration.ApplyOptions);

// Les erreurs sont renvoyées au format « problem details », en français et sans détail technique (SS §10).
// Les clés des champs refusés s'écrivent comme dans le JSON : « newEmail », et non « NewEmail ».
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = ApiErrorConfiguration.PrepareProblem;
});

// HSTS : le navigateur n'utilise plus que HTTPS pendant un an, sous-domaines compris (SS §6).
builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
});

// Les réponses ne disent pas quel serveur web les envoie : l'en-tête « Server: Kestrel » n'aiderait qu'un attaquant (SS §6).
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

var app = builder.Build();

// En tout premier : chaque étape suivante, limites, journal et redirection HTTPS, voit l'adresse et le protocole du client.
app.UseForwardedHeaders();

// Les points de santé sur leur port, et rien d'autre sur ce port.
if (healthPort != null)
{
    app.UseMiddleware<HealthPortMiddleware>(healthPort.Value);
}

// Les jours se comptent à l'heure de Paris (voir UsersCalendar) : sans ce fuseau sur la machine, par exemple dans une image
// sans tzdata, l'API refuse de démarrer, au lieu de répondre 500 aux graphiques, aux stratégies et aux lectures de la banque.
TimeZoneInfo.FindSystemTimeZoneById(UsersCalendar.TimeZoneId);

// Hors du développement, l'API ne démarre pas sans un vrai moyen d'envoyer les e-mails : personne ne pourrait confirmer son
// adresse ni récupérer son compte. Le contrôle vient après la construction : un test peut ainsi fournir son propre envoi.
if (app.Services.GetRequiredService<IEmailSender>() is EmailSenderNotConfigured)
{
    throw new InvalidOperationException(
        "Aucun envoi réel des e-mails n'est branché : hors du développement, l'API refuse de démarrer sans les réglages « "
        + SmtpConfiguration.SectionName + ":… » du serveur SMTP, au lieu d'écrire les e-mails sur le disque.");
}

// Sans Keycloak configuré, le journal technique le dit dès le démarrage : tout jeton sera refusé.
if (keycloakSettings == null)
{
    app.Logger.LogWarning(
        "Keycloak n'est pas configuré : les jetons sont refusés, seules les routes publiques répondent. Ajoute « "
        + KeycloakSettings.IssuerSetting + " » pour les accepter.");
}

// En développement, sans application Enable Banking configurée, le journal technique le dit dès le démarrage.
if (bankProviderSettings == null)
{
    app.Logger.LogWarning(
        "Enable Banking n'est pas configuré : les routes des banques répondent 503. Ajoute « " + BankProviderSettings.ApplicationIdSetting
        + " » et « " + BankProviderSettings.PrivateKeyPathSetting + " » avec dotnet user-secrets.");
}

if (app.Environment.IsDevelopment())
{
    // En développement : la description OpenAPI est publiée,
    // et ASP.NET Core affiche déjà de lui-même le détail des erreurs.
    app.MapOpenApi();
}
else
{
    // En production : des messages d'erreur génériques, et HSTS (SS §6 et §10). Une requête refusée par le serveur, comme un
    // corps trop gros, garde son code et ne va pas au journal comme une panne.
    app.UseExceptionHandler(new ExceptionHandlerOptions
    {
        StatusCodeSelector = ErrorStatusCodeConfiguration.ChooseStatusCode,
        SuppressDiagnosticsCallback = ErrorStatusCodeConfiguration.IsRefusedRequest
    });
    app.UseHsts();
}

// Ajoute les en-têtes de sécurité à chaque réponse (SS §6).
app.UseMiddleware<SecurityHeadersMiddleware>();

// Donne le même format aux erreurs sans contenu, comme une adresse inconnue ou le dépassement d'une limite.
app.UseStatusCodePages();

// Redirige toute requête HTTP vers HTTPS (SS §7). Sans port HTTPS connu, une requête en HTTP vers une route de l'API est refusée.
app.UseHttpsRedirection();
app.UseMiddleware<HttpsOnlyMiddleware>();

// Applique la limite globale de débit (SS §6), en mémoire, avant toute lecture de la base.
app.UseRateLimiter();

// Applique la limite de la route par adresse IP, en base (voir RouteLimitMiddleware), avant toute vérification du jeton. Puis
// reconnaît l'utilisateur à partir de son jeton de Keycloak, applique la limite de la route par utilisateur, et le contrôle
// d'accès (SS §3, §4 et §6).
app.UseMiddleware<RouteLimitMiddleware>(false);
app.UseAuthentication();
app.UseMiddleware<RouteLimitMiddleware>(true);
app.UseAuthorization();

// Relie chaque route à son contrôleur.
app.MapControllers();

// Relie les points de santé, ouverts sans jeton : /health/live et /health/ready.
app.MapWalletFlowHealthChecks();

await app.RunAsync();
return 0;
