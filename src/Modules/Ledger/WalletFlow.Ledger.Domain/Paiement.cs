using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Ledger.Domain;

// Statut d'un paiement à la banque (RG-SYN-04).
public enum StatutPaiement
{
    EnAttente,
    Comptabilise,
}

// Origine de la catégorie d'un paiement (RG-CLA-01).
public enum SourceCategorie
{
    Manuelle,
    Regle,
    Defaut,
}

// Données d'un paiement fournies par la banque (RG-SYN-04).
public sealed record DonneesBancaires(
    string Identifiant,
    DateOnly DateOperation,
    decimal Montant,
    Devise Devise,
    string Libelle,
    string? IdentifiantMarchand,
    decimal? MontantOrigine,
    Devise? DeviseOrigine,
    string? CategorieFournisseur,
    string? CodeMcc,
    bool EnAttente);

// Paiement : reflet de la banque, dont seule la catégorie se modifie (RG-SYN-04 à RG-SYN-07, RG-CLA-01 à RG-CLA-05).
public sealed class Paiement
{
    private Paiement()
    {
    }

    public Guid IdPaiement { get; private set; }

    public Guid IdCompte { get; private set; }

    public IdUtilisateur IdUtilisateur { get; private set; }

    public Guid IdCategorie { get; private set; }

    public string IdentifiantFournisseur { get; private set; } = string.Empty;

    public DateOnly DateOperation { get; private set; }

    public decimal Montant { get; private set; }

    public Devise Devise { get; private set; }

    public string Libelle { get; private set; } = string.Empty;

    public string? CleMarchand { get; private set; }

    public string? NomMarchand { get; private set; }

    public decimal? MontantOrigine { get; private set; }

    public Devise? DeviseOrigine { get; private set; }

    public string? CategorieFournisseur { get; private set; }

    public string? CodeMcc { get; private set; }

    public StatutPaiement Statut { get; private set; }

    public SourceCategorie SourceCategorie { get; private set; }

    public DateTimeOffset ImporteLe { get; private set; }

    public DateTimeOffset ModifieLe { get; private set; }

    public bool ChoixManuel => SourceCategorie == SourceCategorie.Manuelle;

    // Paiement importé, classé par une règle ou par défaut.
    public static Paiement Importer(Guid id, Guid idCompte, IdUtilisateur utilisateur, DonneesBancaires donnees, Guid idCategorie, SourceCategorie source, DateTimeOffset maintenant)
    {
        var paiement = new Paiement
        {
            IdPaiement = id,
            IdCompte = idCompte,
            IdUtilisateur = utilisateur,
            IdentifiantFournisseur = donnees.Identifiant,
            IdCategorie = idCategorie,
            SourceCategorie = source,
            ImporteLe = maintenant,
        };
        paiement.Recopier(donnees, maintenant);
        return paiement;
    }

    // Reprend les données de la banque : montant ou date d'un paiement en attente qui change, ou passage au
    // statut comptabilisé sous le même identifiant (RG-SYN-06). La catégorie reste. Vrai si quelque chose a changé.
    public bool MettreAJour(DonneesBancaires donnees, DateTimeOffset maintenant)
    {
        if (Statut == StatutPaiement.Comptabilise)
        {
            return false;
        }

        var avant = (DateOperation, Montant, Devise, Libelle, CleMarchand, MontantOrigine, DeviseOrigine, CategorieFournisseur, CodeMcc, Statut);
        var modifieAvant = ModifieLe;
        Recopier(donnees, maintenant);
        var change = avant != (DateOperation, Montant, Devise, Libelle, CleMarchand, MontantOrigine, DeviseOrigine, CategorieFournisseur, CodeMcc, Statut);
        if (!change)
        {
            ModifieLe = modifieAvant;
        }

        return change;
    }

    // Catégorie choisie par l'utilisateur pour ce paiement précis (RG-CLA-02).
    public void Choisir(Guid idCategorie, DateTimeOffset maintenant) => Classer(idCategorie, SourceCategorie.Manuelle, maintenant);

    // Catégorie donnée par une règle ou par défaut ; un choix de l'utilisateur n'est jamais écrasé (RG-CLA-03, RG-CLA-06).
    public bool Reclasser(Guid idCategorie, SourceCategorie source, DateTimeOffset maintenant)
    {
        if (ChoixManuel || (IdCategorie == idCategorie && SourceCategorie == source))
        {
            return false;
        }

        Classer(idCategorie, source, maintenant);
        return true;
    }

    // Annule le choix de l'utilisateur : le paiement reprend la catégorie de sa règle ou par défaut (RG-CLA-05).
    public void AnnulerChoix(Guid idCategorie, SourceCategorie source, DateTimeOffset maintenant)
    {
        if (source == SourceCategorie.Manuelle)
        {
            throw new ArgumentOutOfRangeException(nameof(source), "Une annulation ne donne pas de choix manuel.");
        }

        Classer(idCategorie, source, maintenant);
    }

    // Le paiement comptabilisé hérite du choix fait sur le paiement en attente qu'il remplace (RG-SYN-06).
    public void HeriterChoix(Paiement enAttente, DateTimeOffset maintenant)
    {
        if (enAttente.ChoixManuel && !ChoixManuel)
        {
            Classer(enAttente.IdCategorie, SourceCategorie.Manuelle, maintenant);
        }
    }

    // Le paiement comptabilisé hérite du choix gardé d'une attente disparue avant son arrivée (RG-SYN-06).
    public void HeriterChoix(ChoixAttente choix, DateTimeOffset maintenant)
    {
        if (!ChoixManuel)
        {
            Classer(choix.IdCategorie, SourceCategorie.Manuelle, maintenant);
        }
    }

    // Ce qui sert à reconnaître son remplaçant, s'il est en attente.
    public TraceAttente Trace() => new(IdCompte, Devise, Montant, DateOperation, ImporteLe, CleMarchand);

    // Change la catégorie.
    private void Classer(Guid idCategorie, SourceCategorie source, DateTimeOffset maintenant)
    {
        IdCategorie = idCategorie;
        SourceCategorie = source;
        ModifieLe = maintenant < ImporteLe ? ImporteLe : maintenant;
    }

    // Recopie les données de la banque et en déduit le marchand.
    private void Recopier(DonneesBancaires donnees, DateTimeOffset maintenant)
    {
        DateOperation = donnees.DateOperation;
        Montant = donnees.Montant;
        Devise = donnees.Devise;
        Libelle = donnees.Libelle;
        var origine = donnees.MontantOrigine is not null && donnees.DeviseOrigine is not null;
        MontantOrigine = origine ? donnees.MontantOrigine : null;
        DeviseOrigine = origine ? donnees.DeviseOrigine : null;
        CategorieFournisseur = donnees.CategorieFournisseur;
        CodeMcc = donnees.CodeMcc;
        Statut = donnees.EnAttente ? StatutPaiement.EnAttente : StatutPaiement.Comptabilise;
        var marchand = Marchand.Determiner(donnees.IdentifiantMarchand, donnees.Libelle);
        CleMarchand = marchand?.Cle;
        NomMarchand = marchand?.Nom;
        ModifieLe = maintenant < ImporteLe ? ImporteLe : maintenant;
    }
}
