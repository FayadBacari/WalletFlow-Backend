using System.Text.Json.Serialization;
using JasperFx;
using JasperFx.CodeGeneration;
using Scalar.AspNetCore;
using WalletFlow.Api.Socle;
using WalletFlow.Banking.Infrastructure;
using WalletFlow.Ledger.Infrastructure;
using WalletFlow.Notifications.Infrastructure;
using WalletFlow.ServiceDefaults;
using WalletFlow.Subscriptions.Infrastructure;
using WalletFlow.Users.Infrastructure;
using Wolverine;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 64 * 1024;
});

builder.AjouterServiceDefaults();
builder.Services.AjouterSocle(builder.Configuration);
builder.Services.AjouterSecurite(builder.Configuration);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GestionErreurs>();

// Une liaison de paramètre ratée lève une exception, traduite en problème avec un code par GestionErreurs.
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi(ContratOpenApi.Configurer);

builder.Services.AjouterModuleUsers(builder.Configuration);
builder.Services.AjouterModuleBanking(builder.Configuration);
builder.Services.AjouterModuleLedger();
builder.Services.AjouterModuleSubscriptions();
builder.Services.AjouterModuleNotifications(builder.Configuration);

// Hors développement, le code des gestionnaires Wolverine est chargé depuis Internal/Generated (codegen write),
// jamais compilé au démarrage ; aucune table n'est créée par l'application (migrations, §5).
builder.Services.CritterStackDefaults(defauts =>
{
    defauts.Development.GeneratedCodeMode = TypeLoadMode.Auto;
    defauts.Production.GeneratedCodeMode = TypeLoadMode.Static;
    defauts.Production.SourceCodeWritingEnabled = false;
    defauts.Production.ResourceAutoCreate = AutoCreate.None;
});
builder.Host.UseWolverine(options => Messagerie.Configurer(options, builder.Configuration));

var app = builder.Build();
HotesAutorises.Verifier(app.Configuration, app.Environment);
Mandataires.Verifier(app.Configuration, app.Environment);

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

// Les sondes de santé interrogent le conteneur en HTTP direct : elles ne sont jamais redirigées.
app.UseWhen(
    contexte => !contexte.Request.Path.StartsWithSegments("/sante", StringComparison.Ordinal),
    branche => branche.UseHttpsRedirection());
app.UtiliserEntetesSecurite();
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UtiliserSessionUtilisateur();

app.MapperSante();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference().AllowAnonymous();
}

app.MapperModuleUsers();
app.MapperModuleBanking();
app.MapperModuleLedger();
app.MapperModuleSubscriptions();
app.MapperModuleNotifications();

// Démarre l'API, ou exécute une commande de l'outil Wolverine (codegen write, par exemple).
return await app.RunJasperFxCommands(args);

// Point d'entrée visible des tests (WebApplicationFactory).
public partial class Program
{
    protected Program()
    {
    }
}
