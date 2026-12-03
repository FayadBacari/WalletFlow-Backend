namespace WalletFlow.Domain.UsersAndSecurity;

// La durée de validité des liens envoyés par e-mail (GR Auth).
public static class EmailTokenValidityDurations
{
    public static readonly TimeSpan TwoFactorDeactivationLink = TimeSpan.FromHours(24);
}
