using WalletFlow.Application.UserAccounts;

namespace WalletFlow.Tests.Fakes;

// Les inscriptions des tests : par défaut, le visiteur accepte les CGU et confirme avoir au moins 18 ans.
public static class TestRegistrations
{
    // Une inscription avec cette adresse et ce mot de passe, les deux cases cochées.
    public static RegistrationAttempt Accepting(string emailAddress, string password)
    {
        return new RegistrationAttempt { EmailAddress = emailAddress, Password = password, AcceptsTerms = true, ConfirmsAdult = true };
    }
}
