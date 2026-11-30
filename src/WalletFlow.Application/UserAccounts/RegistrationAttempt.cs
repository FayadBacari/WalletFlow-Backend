namespace WalletFlow.Application.UserAccounts;

// Ce que l'inscription reçoit de la route : l'adresse et le mot de passe tapés, et les deux cases des CGU.
// Une classe plutôt qu'un record : un record afficherait le mot de passe si on l'écrivait dans un journal.
public class RegistrationAttempt
{
    public required string EmailAddress { get; init; }
    public required string Password { get; init; }

    // La case « j'accepte les conditions générales d'utilisation ».
    public required bool AcceptsTerms { get; init; }

    // La case « j'ai au moins 18 ans », que les CGU demandent.
    public required bool ConfirmsAdult { get; init; }
}
