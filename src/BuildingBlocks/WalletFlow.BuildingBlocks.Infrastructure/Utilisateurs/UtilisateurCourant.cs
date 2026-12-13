using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.BuildingBlocks.Infrastructure.Utilisateurs;

// Utilisateur du traitement en cours, une instance par portée d'injection (requête HTTP ou message).
// Il ne peut être posé qu'une fois : un traitement ne change jamais d'utilisateur en cours de route.
public sealed class UtilisateurCourant : IUtilisateurCourant
{
    private IdUtilisateur? _id;

    public string? SubKeycloak { get; private set; }

    public IdUtilisateur Id => _id ?? throw new InvalidOperationException("L'utilisateur courant n'est pas encore connu.");

    public bool EstConnu => _id.HasValue;

    // Pose l'identifiant Keycloak lu dans un jeton déjà validé.
    public void DefinirSub(string sub)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sub);
        if (SubKeycloak is not null && !string.Equals(SubKeycloak, sub, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("L'utilisateur courant est déjà posé.");
        }

        SubKeycloak = sub;
    }

    // Pose l'identifiant interne (après lecture du profil, ou depuis un message).
    public void DefinirId(IdUtilisateur id)
    {
        if (_id.HasValue && _id.Value != id)
        {
            throw new InvalidOperationException("L'utilisateur courant est déjà posé.");
        }

        _id = id;
    }
}
