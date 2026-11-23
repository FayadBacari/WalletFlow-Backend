using WalletFlow.Domain.AccountsAndCategories;

namespace WalletFlow.Application.BankConnections;

// Une connexion telle que l'utilisateur la voit : sa banque, son état à cet instant, la fin de son autorisation, l'avertissement
// des 7 jours, et ses comptes. Status vaut « expirée » dès que la date de fin est passée, même si la tâche de fond ne l'a pas
// encore notée. Aucun identifiant du prestataire n'y est : ni la session, ni les comptes chez la banque (SS §7).
public record BankConnectionView(
    Guid Id,
    string BankName,
    BankConnectionStatus Status,
    DateTime AuthorizationExpiresAt,
    bool IsEndingSoon,
    List<BankAccountView> Accounts);

// Un compte bancaire tel que l'utilisateur le voit : son nom, son dernier solde en centimes, et sa date.
public record BankAccountView(Guid Id, string Name, int BalanceInCents, DateTime BalanceUpdatedAt)
{
    // Donne la vue de ce compte.
    public static BankAccountView Of(BankAccount account)
    {
        return new BankAccountView(account.Id, account.Name, account.BalanceInCents, account.BalanceUpdatedAt);
    }
}
