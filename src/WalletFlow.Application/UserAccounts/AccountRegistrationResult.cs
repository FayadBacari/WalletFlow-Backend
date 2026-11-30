namespace WalletFlow.Application.UserAccounts;

// Résultat d'une demande d'inscription : toujours une seule des formes écrites dans ce fichier.
// Il ne dit jamais si l'adresse était déjà utilisée (SS §2).
public abstract class AccountRegistrationResult
{
    // Constructeur privé : aucune autre forme ne peut être créée en dehors de ce fichier.
    private AccountRegistrationResult()
    {
    }

    // La demande est acceptée : son e-mail attend dans la file, que l'adresse soit libre ou déjà utilisée. La file l'envoie
    // ensuite, et le réessaie s'il ne part pas (SS §9).
    public sealed class Accepted : AccountRegistrationResult
    {
    }

    // La demande ne respecte pas les règles : adresse, mot de passe, ou CGU non acceptées. Plusieurs refus peuvent arriver ensemble.
    public sealed class RefusedByRules : AccountRegistrationResult
    {
        public required bool IsEmailInvalid { get; init; }
        public required bool IsPasswordInvalid { get; init; }

        // Le visiteur n'a pas accepté les CGU, ou n'a pas confirmé avoir au moins 18 ans.
        public required bool AreTermsRefused { get; init; }
    }

    // Le mot de passe figure dans une fuite de données connue (SS §2) : rien n'est écrit ni envoyé. Le refus ne dépend que du
    // mot de passe : il ne dit rien de l'adresse.
    public sealed class PasswordBreached : AccountRegistrationResult
    {
    }

    // Trop de demandes pour cette adresse, qu'un compte existe ou non (SS §6).
    public sealed class TooManyRequests : AccountRegistrationResult
    {
    }

    // L'inscription n'a pas pu être enregistrée : à chaque passage, une autre requête changeait la même adresse au même instant.
    // Le visiteur réessaie plus tard ; rien n'a été écrit.
    public sealed class NotSaved : AccountRegistrationResult
    {
    }
}
