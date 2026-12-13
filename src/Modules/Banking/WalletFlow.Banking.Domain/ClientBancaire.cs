using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Banking.Domain;

// Client de l'utilisateur chez le fournisseur bancaire, identifié par un identifiant externe opaque :
// aucune donnée personnelle n'est transmise (RG-CNX-02).
public sealed class ClientBancaire
{
    private ClientBancaire()
    {
    }

    public IdUtilisateur IdUtilisateur { get; private set; }

    public string IdentifiantFournisseur { get; private set; } = string.Empty;

    public Guid IdentifiantExterne { get; private set; }

    public DateTimeOffset CreeLe { get; private set; }

    // Client créé chez le fournisseur.
    public static ClientBancaire Creer(IdUtilisateur idUtilisateur, string identifiantFournisseur, Guid identifiantExterne, DateTimeOffset maintenant) => new()
    {
        IdUtilisateur = idUtilisateur,
        IdentifiantFournisseur = identifiantFournisseur,
        IdentifiantExterne = identifiantExterne,
        CreeLe = maintenant,
    };
}
