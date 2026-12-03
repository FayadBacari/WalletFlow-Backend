namespace WalletFlow.Domain.UsersAndSecurity;

// Durée et limite des appareils d'un compte (SS §3, DD §4.2 et §12).
public static class DeviceRules
{
    // Un appareil, c'est-à-dire une installation de l'application, est gardé un an après sa dernière utilisation : passé ce délai,
    // il est oublié, sauf le plus récent du compte, qui garde l'alerte « nouvel appareil » après une longue absence.
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(365);

    // Au plus ce nombre d'appareils connus par compte : un nouvel appareil fait oublier le moins récemment utilisé.
    public const int MaximumDevicesPerAccount = 20;
}
