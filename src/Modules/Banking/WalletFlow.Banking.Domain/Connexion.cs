using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Banking.Domain;

// État d'une connexion bancaire (RG-CNX-06).
public enum EtatConnexion
{
    Active,
    ConsentementExpire,
    EnErreur,
}

// Connexion d'un utilisateur à une banque via le fournisseur bancaire (RG-CNX-03 à RG-CNX-09, RG-SYN-02,
// RG-SYN-03, RG-SYN-08, RG-ALE-03).
public sealed class Connexion
{
    // Durée d'échecs consécutifs au-delà de laquelle la connexion passe en erreur (RG-SYN-08).
    public static readonly TimeSpan DureeAvantErreur = TimeSpan.FromDays(3);

    // Délai avant la fin du consentement à partir duquel l'utilisateur est prévenu (RG-ALE-05).
    public static readonly TimeSpan PreavisConsentement = TimeSpan.FromDays(7);

    // Durée pendant laquelle une seconde connexion refusée à cette banque est signalée (RG-CNX-05).
    public static readonly TimeSpan DureeSignalDoublon = TimeSpan.FromHours(1);

    // Recul minimal de la fin du consentement qui fait un renouvellement (RG-CNX-08). La base garde les dates à la
    // microseconde et le fournisseur peut en donner de plus précises : une fin relue qui ne diffère que par sa
    // précision n'est pas un nouveau consentement. Un vrai renouvellement la repousse de plusieurs jours.
    private static readonly TimeSpan ReculRenouvellement = TimeSpan.FromSeconds(1);

    private Connexion()
    {
    }

    public Guid IdConnexion { get; private set; }

    public IdUtilisateur IdUtilisateur { get; private set; }

    public string IdentifiantFournisseur { get; private set; } = string.Empty;

    public string CodeBanque { get; private set; } = string.Empty;

    public string NomBanque { get; private set; } = string.Empty;

    public EtatConnexion Etat { get; private set; }

    public DateTimeOffset FinConsentement { get; private set; }

    public DateTimeOffset? PremierImportFiniLe { get; private set; }

    public DateTimeOffset? DerniereSynchroLe { get; private set; }

    public DateTimeOffset? EchecsDepuis { get; private set; }

    public DateTimeOffset? ActualisationPossibleLe { get; private set; }

    // Dernière tentative de connecter une seconde fois cette banque, révoquée (RG-CNX-05).
    public DateTimeOffset? TentativeDoublonLe { get; private set; }

    public DateTimeOffset CreeLe { get; private set; }

    // Connexion terminée avec succès chez le fournisseur : elle naît active (RG-CNX-01, RG-CNX-04).
    public static Connexion Creer(
        Guid id,
        IdUtilisateur idUtilisateur,
        string identifiantFournisseur,
        string codeBanque,
        string nomBanque,
        DateTimeOffset finConsentement,
        DateTimeOffset maintenant) => new()
        {
            IdConnexion = id,
            IdUtilisateur = idUtilisateur,
            IdentifiantFournisseur = identifiantFournisseur,
            CodeBanque = Tronquer(codeBanque, 100),
            NomBanque = Tronquer(nomBanque, 200) is { Length: > 0 } nom ? nom : Tronquer(codeBanque, 100),
            Etat = EtatConnexion.Active,
            FinConsentement = finConsentement,
            CreeLe = maintenant,
        };

    // Vrai si l'utilisateur peut demander une actualisation maintenant (RG-SYN-03).
    public bool PeutActualiser(DateTimeOffset maintenant) =>
        Etat == EtatConnexion.Active && (ActualisationPossibleLe is null || ActualisationPossibleLe <= maintenant);

    // Date à partir de laquelle le fournisseur autorise la prochaine actualisation.
    public void FixerActualisationPossible(DateTimeOffset? date) => ActualisationPossibleLe = date;

    // Consentement valide lu chez le fournisseur (RG-CNX-08). Un consentement expiré, ou un nouveau consentement
    // (fin repoussée d'au moins une seconde), rend la connexion active et oublie ses échecs, même en erreur :
    // l'utilisateur vient de la renouveler. Vrai si c'est un renouvellement effectif.
    public bool Renouveler(DateTimeOffset finConsentement)
    {
        var renouvelee = Etat == EtatConnexion.ConsentementExpire || finConsentement - FinConsentement >= ReculRenouvellement;
        FinConsentement = finConsentement;
        if (renouvelee)
        {
            Etat = EtatConnexion.Active;
            EchecsDepuis = null;
        }

        return renouvelee;
    }

    // Une seconde connexion à cette banque vient d'être refusée et révoquée : l'application propose de
    // renouveler celle-ci (RG-CNX-05).
    public void SignalerTentativeDoublon(DateTimeOffset maintenant) => TentativeDoublonLe = maintenant;

    // Vrai si une seconde connexion à cette banque a été refusée il y a moins d'une heure.
    public bool DoublonRecent(DateTimeOffset maintenant) =>
        TentativeDoublonLe is { } le && maintenant - le < DureeSignalDoublon && le <= maintenant;

    // Consentement arrivé à sa fin ou révoqué (RG-CNX-07). Vrai si l'état vient de changer.
    public bool ExpirerConsentement()
    {
        if (Etat == EtatConnexion.ConsentementExpire)
        {
            return false;
        }

        Etat = EtatConnexion.ConsentementExpire;
        EchecsDepuis = null;
        return true;
    }

    // Synchronisation réussie : les échecs sont oubliés et une connexion en erreur redevient active.
    public void EnregistrerSynchro(DateTimeOffset maintenant)
    {
        DerniereSynchroLe = maintenant;
        EchecsDepuis = null;
        if (Etat == EtatConnexion.EnErreur)
        {
            Etat = EtatConnexion.Active;
        }
    }

    // Synchronisation en échec : après 3 jours d'échecs consécutifs, la connexion passe en erreur (RG-SYN-08).
    // Vrai si elle vient de passer en erreur.
    public bool EnregistrerEchec(DateTimeOffset maintenant)
    {
        if (Etat != EtatConnexion.Active)
        {
            return false;
        }

        EchecsDepuis ??= maintenant;
        if (maintenant - EchecsDepuis.Value < DureeAvantErreur)
        {
            return false;
        }

        Etat = EtatConnexion.EnErreur;
        return true;
    }

    // Fin du premier import : les paiements importés ensuite peuvent déclencher des alertes (RG-ALE-03).
    public void TerminerPremierImport(DateTimeOffset maintenant) => PremierImportFiniLe ??= maintenant;

    // Vrai si le consentement finit dans les 7 jours et n'est pas encore fini (RG-ALE-05).
    public bool ConsentementBientotFini(DateTimeOffset maintenant) =>
        Etat != EtatConnexion.ConsentementExpire
        && FinConsentement > maintenant
        && FinConsentement - maintenant <= PreavisConsentement;

    // Texte enregistrable, sans espaces aux bords, coupé à la longueur permise par la base.
    private static string Tronquer(string? texte, int longueur) => Textes.Couper(Textes.Enregistrable(texte ?? string.Empty).Trim(), longueur).TrimEnd();
}
