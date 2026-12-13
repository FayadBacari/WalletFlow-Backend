namespace WalletFlow.BuildingBlocks.Valeurs;

// Dates vues par l'utilisateur : l'application vise la France, les jours sont ceux de Paris.
public static class DatesParis
{
    // Fuseau de Paris, chargé une seule fois pour toute l'application.
    public static TimeZoneInfo Fuseau { get; } = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

    // Jour à Paris d'un instant.
    public static DateOnly Jour(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Fuseau).DateTime);
}
