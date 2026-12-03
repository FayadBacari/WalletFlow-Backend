namespace WalletFlow.Api.Contracts;

// Données envoyées à la première connexion par Keycloak pour créer l'espace WalletFlow. Seuls ces deux champs sont lus :
// l'adresse et l'identifiant du compte viennent du jeton, et personne ne peut choisir son rôle (SS §4).
public class CreateProfileRequest
{
    // La case « j'accepte les conditions générales d'utilisation » : absente, elle vaut non, et la création est refusée.
    public bool AcceptsTerms { get; set; }

    // La case « j'ai au moins 18 ans », que les CGU demandent : absente, elle vaut non, et la création est refusée.
    public bool ConfirmsAdult { get; set; }
}
