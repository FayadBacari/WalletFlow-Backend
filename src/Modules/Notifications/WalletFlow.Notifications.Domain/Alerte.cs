using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Notifications.Domain;

// Type d'alerte (RG-ALE-01, RG-ALE-02, RG-ALE-05).
public enum TypeAlerte
{
    Doublon,
    HaussePrix,
    ConsentementBientotExpire,
    ConsentementExpire,
    ConnexionEnErreur,
}

// Alerte d'un utilisateur : une seule par événement (RG-ALE-06), lue ou non lue (RG-ALE-07).
public sealed class Alerte
{
    // Longueur maximale du nom de l'abonnement ou de la banque (MPD).
    public const int LongueurNomMax = 200;

    // Durée de conservation (RG-ALE-07).
    public const int MoisConservation = 12;

    private Alerte()
    {
    }

    public Guid IdAlerte { get; private set; }

    public IdUtilisateur IdUtilisateur { get; private set; }

    public Guid? IdAbonnement { get; private set; }

    public Guid? IdConnexion { get; private set; }

    public TypeAlerte Type { get; private set; }

    public string CleEvenement { get; private set; } = string.Empty;

    public string NomSujet { get; private set; } = string.Empty;

    public decimal? MontantPrecedent { get; private set; }

    public decimal? Montant { get; private set; }

    public Devise? Devise { get; private set; }

    public DateOnly? DatePrecedente { get; private set; }

    public DateOnly? DateEvenement { get; private set; }

    public DateTimeOffset CreeLe { get; private set; }

    public DateTimeOffset? LueLe { get; private set; }

    // Prélèvement en double : le plus ancien des deux débits d'abord ; la paire de paiements fait l'événement.
    public static Alerte Doublon(Guid id, IdUtilisateur utilisateur, Guid idAbonnement, string nom, Debit premier, Debit second, Devise devise, DateTimeOffset maintenant)
    {
        var (ancien, recent) = premier.Date <= second.Date ? (premier, second) : (second, premier);
        var (petit, grand) = premier.IdPaiement.CompareTo(second.IdPaiement) <= 0 ? (premier.IdPaiement, second.IdPaiement) : (second.IdPaiement, premier.IdPaiement);
        return new Alerte
        {
            IdAlerte = id,
            IdUtilisateur = utilisateur,
            IdAbonnement = idAbonnement,
            Type = TypeAlerte.Doublon,
            CleEvenement = $"doublon:{petit:N}:{grand:N}",
            NomSujet = Nom(nom, "Abonnement"),
            MontantPrecedent = ancien.Montant,
            Montant = recent.Montant,
            Devise = devise,
            DatePrecedente = ancien.Date,
            DateEvenement = recent.Date,
            CreeLe = maintenant,
        };
    }

    // Hausse de prix : le débit plus cher fait l'événement.
    public static Alerte Hausse(Guid id, IdUtilisateur utilisateur, Guid idAbonnement, string nom, decimal montantPrecedent, Debit nouveau, Devise devise, DateTimeOffset maintenant)
    {
        if (nouveau.Montant <= montantPrecedent)
        {
            throw new ArgumentException("Une hausse de prix augmente le montant.", nameof(nouveau));
        }

        return new Alerte
        {
            IdAlerte = id,
            IdUtilisateur = utilisateur,
            IdAbonnement = idAbonnement,
            Type = TypeAlerte.HaussePrix,
            CleEvenement = $"hausse:{nouveau.IdPaiement:N}",
            NomSujet = Nom(nom, "Abonnement"),
            MontantPrecedent = montantPrecedent,
            Montant = nouveau.Montant,
            Devise = devise,
            DateEvenement = nouveau.Date,
            CreeLe = maintenant,
        };
    }

    // Alerte d'une connexion : consentement bientôt expiré ou expiré (la date de fin fait l'événement), connexion
    // en erreur (le jour du passage en erreur fait l'événement).
    public static Alerte Connexion(Guid id, IdUtilisateur utilisateur, TypeAlerte type, Guid idConnexion, string nomBanque, DateOnly date, DateTimeOffset maintenant)
    {
        var prefixe = type switch
        {
            TypeAlerte.ConsentementBientotExpire => "consentement_bientot_expire",
            TypeAlerte.ConsentementExpire => "consentement_expire",
            TypeAlerte.ConnexionEnErreur => "connexion_en_erreur",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Ce type n'est pas une alerte de connexion."),
        };
        return new Alerte
        {
            IdAlerte = id,
            IdUtilisateur = utilisateur,
            IdConnexion = idConnexion,
            Type = type,
            CleEvenement = $"{prefixe}:{idConnexion:N}:{date:yyyy-MM-dd}",
            NomSujet = Nom(nomBanque, "Banque"),
            DateEvenement = date,
            CreeLe = maintenant,
        };
    }

    // Marque l'alerte comme lue ; sans effet si elle l'est déjà.
    public void MarquerLue(DateTimeOffset maintenant) => LueLe ??= maintenant < CreeLe ? CreeLe : maintenant;

    // Nom affichable : espaces réduits, sans caractère de contrôle, 200 caractères au plus ; le nom par défaut s'il
    // ne reste rien.
    public static string Nom(string? nom, string parDefaut)
    {
        var propre = string.Join(' ', Textes.Enregistrable((nom ?? string.Empty).Normalize(System.Text.NormalizationForm.FormC))
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return propre.Length == 0 ? parDefaut : Textes.Couper(propre, LongueurNomMax).TrimEnd();
    }
}

// Débit d'un abonnement cité par une alerte.
public sealed record Debit(Guid IdPaiement, DateOnly Date, decimal Montant);
