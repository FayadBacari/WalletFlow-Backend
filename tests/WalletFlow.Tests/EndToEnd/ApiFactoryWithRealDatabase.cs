using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Application.BankConnections;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Security;
using WalletFlow.Tests.Api;
using WalletFlow.Tests.Fakes;
using WalletFlow.Tests.Infrastructure;

namespace WalletFlow.Tests.EndToEnd;

// Lance la vraie API sur la base de test, avec tout son branchement : injection des dépendances, unité de travail, dépôts,
// EF Core et tâches de fond. Seul l'envoi des e-mails est remplacé, pour que le test lise les liens.
// Ces tests écrivent pour de vrai dans la base de test : chacun efface lui-même son compte à la fin.
public class ApiFactoryWithRealDatabase : WebApplicationFactory<Program>
{
    public FakeEmailSender EmailSender { get; } = new FakeEmailSender();

    // Le prestataire bancaire est remplacé aussi : les tests n'appellent jamais une vraie banque.
    public FakeBankDataProvider BankProvider { get; } = new FakeBankDataProvider();

    // Les clients de test parlent à l'API en HTTPS, comme le site : en HTTP simple, ses routes refusent toute requête (voir
    // HttpsOnlyMiddleware).
    public ApiFactoryWithRealDatabase()
    {
        ClientOptions.BaseAddress = new Uri("https://localhost");
    }

    // Branche l'API sur la base de test avant son démarrage (nom imposé par le framework).
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        TestApiSettings.Apply(builder, TwoFactorTestTools.CreateEncryptionKey());
        builder.UseSetting("ConnectionStrings:WalletFlowDatabase", LocalTestDatabase.ReadConnectionString());

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IEmailSender>(EmailSender);
            services.AddSingleton<IBankDataProvider>(BankProvider);

            // Les limites de débit comptent en mémoire, pour cette seule API : en base, les essais de tous les tests, venus de la
            // même adresse, s'additionneraient d'un lancement à l'autre. Le vrai compteur a ses propres tests, sur la vraie base.
            services.AddSingleton<IAttemptCounter>(new FakeAttemptCounter(TimeProvider.System));

            // Un test peut donner une adresse IP à ses requêtes, pour la retrouver dans le vrai journal.
            services.AddSingleton<IStartupFilter, VisitorAddressStartupFilter>();
            ResponseContractCheck.AddTo(services);
        });
    }
}
