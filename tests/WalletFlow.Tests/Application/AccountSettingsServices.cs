using WalletFlow.Application.AccountDeletion;
using WalletFlow.Application.AccountSettings;
using WalletFlow.Application.DataExport;
using WalletFlow.Application.Security;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Application;

// Crée les services du compte et des données personnelles avec les faux outils d'AccountServicesWithFakeTools : la base, Keycloak
// et l'horloge sont faux ; les jetons sont les vrais.
public static class AccountSettingsServices
{
    // Crée le service qui change le nom et le prénom.
    public static PersonalNameChangeService CreatePersonalNameChange(AccountServicesWithFakeTools tools)
    {
        return new PersonalNameChangeService(tools.AccountRepository, tools.CreateSavingService());
    }

    // Crée le service qui lit le profil, avec le faux Keycloak des outils.
    public static ProfileService CreateProfile(AccountServicesWithFakeTools tools)
    {
        return new ProfileService(tools.AccountRepository, tools.Keycloak);
    }

    // Crée le service qui donne le fichier des données, avec la vraie limite de 3 essais par heure, sur l'horloge des outils.
    public static DataExportService CreateDataExport(AccountServicesWithFakeTools tools, FakeDataExportRepository exportRepository, IAttemptCounter limiter)
    {
        return new DataExportService(
            exportRepository,
            limiter,
            tools.AccountRepository,
            tools.CreateSecurityJournal(),
            tools.Keycloak,
            tools.Clock);
    }

    // Crée la révocation des banques d'un compte en suppression, avec le faux prestataire des outils.
    public static DeletedAccountBankRevocation CreateBankRevocation(AccountServicesWithFakeTools tools)
    {
        return new DeletedAccountBankRevocation(
            tools.BankRepository,
            tools.AccountRepository,
            tools.BankProvider,
            tools.CreateSavingService(),
            tools.CreateSecurityJournal());
    }

    // Crée le service qui reçoit les demandes de suppression.
    public static AccountDeletionService CreateAccountDeletion(AccountServicesWithFakeTools tools)
    {
        return new AccountDeletionService(
            tools.AccountRepository,
            tools.EmailRequests,
            tools.CreateSavingService(),
            tools.CreateSecurityJournal(),
            new AccountDeletionFollowUp(CreateBankRevocation(tools), tools.Keycloak),
            tools.Clock);
    }

    // Crée le service qui efface les comptes dont la suppression est demandée depuis 30 jours.
    public static AccountErasureService CreateAccountErasure(AccountServicesWithFakeTools tools)
    {
        return new AccountErasureService(tools.AccountRepository, tools.EmailRequests, tools.CreateSavingService(), tools.Keycloak, tools.Clock);
    }
}
