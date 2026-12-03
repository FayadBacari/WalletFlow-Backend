using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Domain;

// Vérifie les règles que le profil garde lui-même : l'alerte des connexions par code de secours (GR Notifications, DD §3).
public class UserAccountRulesTests
{
    // Chaque connexion par code de secours n'est signalée qu'une fois : une connexion aussi ancienne que la dernière signalée, ou
    // plus ancienne, ne change rien (GR Notifications).
    [Fact]
    public void BackupCodeLoginIsSignalledOnlyWhenNewer()
    {
        var account = new User { Email = "utilisateur@exemple.test", KeycloakSubject = Guid.NewGuid() };
        var login = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        Assert.True(account.RecordBackupCodeAlert(login));
        Assert.False(account.RecordBackupCodeAlert(login));
        Assert.False(account.RecordBackupCodeAlert(login.AddSeconds(-1)));
        Assert.Equal(login, account.LastBackupCodeAlertAt);
        Assert.True(account.RecordBackupCodeAlert(login.AddMilliseconds(1)));
        Assert.Equal(login.AddMilliseconds(1), account.LastBackupCodeAlertAt);
    }
}
