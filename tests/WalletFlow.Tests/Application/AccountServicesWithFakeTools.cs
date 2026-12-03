using System.Net;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Security;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Application;

// Prépare les services du compte pour les tests : la base, Keycloak et l'horloge sont faux, les jetons sont les vrais. Chaque
// compte est un profil Keycloak, avec son compte au faux Keycloak.
public class AccountServicesWithFakeTools
{
    public const string AccountEmail = "utilisateur@exemple.test";

    public static readonly IPAddress IpAddress = IPAddress.Parse("203.0.113.7");

    public FakeUserAccountRepository AccountRepository { get; } = new FakeUserAccountRepository();
    public FakeSecurityEventRepository SecurityEventRepository { get; } = new FakeSecurityEventRepository();
    public FakeDeviceRepository DeviceRepository { get; } = new FakeDeviceRepository();
    public FakeDatabaseUnitOfWork UnitOfWork { get; }
    public FakeEmailRequestRepository EmailRequests { get; } = new FakeEmailRequestRepository();
    public FakeBankConnectionRepository BankRepository { get; } = new FakeBankConnectionRepository();
    public FakeBankDataProvider BankProvider { get; } = new FakeBankDataProvider();
    public FakeKeycloakAccounts Keycloak { get; } = new FakeKeycloakAccounts();
    public FakeTimeProvider Clock { get; } = new FakeTimeProvider();
    public RandomSecureTokenGenerator TokenGenerator { get; } = new RandomSecureTokenGenerator();

    // Relie les faux accès à la fausse unité de travail.
    public AccountServicesWithFakeTools()
    {
        UnitOfWork = new FakeDatabaseUnitOfWork(AccountRepository, DeviceRepository, SecurityEventRepository, EmailRequests, BankRepository);
        BankRepository.Users = AccountRepository.SavedUsers;
    }

    // Le moment de la fausse horloge, en UTC.
    public DateTime Now => Clock.GetUtcNow().UtcDateTime;

    // Crée le service qui enregistre les changements, avec ses réessais.
    public DatabaseChangesSavingService CreateSavingService()
    {
        return new DatabaseChangesSavingService(UnitOfWork);
    }

    // Crée le service qui écrit dans le faux journal de sécurité.
    public SecurityJournalService CreateSecurityJournal()
    {
        return new SecurityJournalService(SecurityEventRepository, Clock);
    }

    // Ajoute à la fausse base un profil, avec son compte au faux Keycloak, et le rend.
    public User AddAccount(string emailAddress = AccountEmail)
    {
        var account = new User { Email = emailAddress, KeycloakSubject = Guid.NewGuid() };
        AccountRepository.SavedUsers.Add(account);
        Keycloak.Add(account.KeycloakSubject, emailAddress);

        return account;
    }

    // Compte les événements de ce type et de ce résultat dans le faux journal.
    public int CountSecurityEvents(SecurityEventType type, SecurityEventResult result)
    {
        return SecurityEventRepository.SavedSecurityEvents.Count(securityEvent => securityEvent.Type == type && securityEvent.Result == result);
    }
}
