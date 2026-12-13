using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.BuildingBlocks.Application;

// Utilisateur au nom duquel le traitement en cours s'exécute.
// Il vient toujours du jeton (requête HTTP) ou du message (traitement en arrière-plan), jamais d'un paramètre.
public interface IUtilisateurCourant
{
    // Identifiant Keycloak (sub), connu seulement pendant une requête HTTP.
    string? SubKeycloak { get; }

    // Identifiant interne ; lève une exception s'il n'est pas encore connu.
    IdUtilisateur Id { get; }

    // Vrai quand l'identifiant interne est connu.
    bool EstConnu { get; }
}
