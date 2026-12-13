namespace WalletFlow.BuildingBlocks.Infrastructure.Http;

// Marque un point d'entrée utilisable avant l'acceptation des CGU en vigueur (RG-USR-05) :
// lecture du profil, acceptation, export et suppression du compte.
public sealed class AutoriseSansCgu
{
    public static AutoriseSansCgu Instance { get; } = new();
}

// Noms des politiques de limitation de débit (§7). La limite générale, par utilisateur ou par adresse IP,
// s'applique à tous les points d'entrée sans être nommée.
public static class LimitesDebit
{
    // Limite stricte des opérations coûteuses, comptée par utilisateur et par point d'entrée : connexion d'une
    // banque, actualisation, renouvellement, export, suppression. Dix actualisations ne retardent pas un export.
    public const string Couteuse = "couteuse";

    // Limite par adresse IP des callbacks de Salt Edge, hors limites générales : ils viennent de quelques
    // adresses seulement, pour tous les utilisateurs à la fois.
    public const string Callbacks = "callbacks";

    // Chemin des callbacks de Salt Edge.
    public const string CheminCallbacks = "/v1/salt-edge/callbacks";
}
