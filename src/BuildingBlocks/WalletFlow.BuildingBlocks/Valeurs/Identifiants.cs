namespace WalletFlow.BuildingBlocks.Valeurs;

// Fabrique d'identifiants UUID v7 : triés dans le temps, donc favorables aux index.
public static class Identifiants
{
    // Nouvel identifiant daté par l'horloge fournie.
    public static Guid Nouveau(TimeProvider horloge) => Guid.CreateVersion7(horloge.GetUtcNow());
}
