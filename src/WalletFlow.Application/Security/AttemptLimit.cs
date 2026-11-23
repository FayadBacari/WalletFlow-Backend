namespace WalletFlow.Application.Security;

// Une limite de débit (SS §6) : son nom, qui sépare ses compteurs de ceux des autres limites, le nombre d'essais permis, et la
// fenêtre glissante où ils comptent.
public sealed record AttemptLimit(string Name, int Maximum, TimeSpan Window);

// Les limites que les cas d'utilisation comptent eux-mêmes, en plus de celles des routes (SS §6). Chacune compte en base : toutes
// les instances de l'API partagent ses compteurs, et un redémarrage ne les remet pas à zéro.
public static class AttemptLimits
{
    // Inscription : 3 par heure et par adresse e-mail, qu'un compte existe ou non.
    public static readonly AttemptLimit SignupPerEmailAddress = new AttemptLimit("inscription-par-adresse-e-mail", 3, TimeSpan.FromHours(1));

    // Mot de passe oublié : 3 par heure et par adresse e-mail. Son compteur est séparé de celui de l'inscription : sinon, des
    // inscriptions avec l'adresse d'une victime l'empêcheraient de retrouver son mot de passe.
    public static readonly AttemptLimit RecoveryPerEmailAddress = new AttemptLimit("recuperation-par-adresse-e-mail", 3, TimeSpan.FromHours(1));

    // Changement d'adresse : 3 par heure et par nouvelle adresse, avec son propre compteur, pour la même raison.
    public static readonly AttemptLimit EmailChangePerNewAddress = new AttemptLimit("changement-d-adresse-par-nouvelle-adresse", 3, TimeSpan.FromHours(1));

    // Téléchargement des données : 3 essais par heure et par utilisateur, bons ou mauvais.
    public static readonly AttemptLimit DataExportPerUser = new AttemptLimit("telechargement-par-utilisateur", 3, TimeSpan.FromHours(1));

    // Mise à jour des comptes : 1 par minute et par utilisateur.
    public static readonly AttemptLimit BankUpdatePerUser = new AttemptLimit("mise-a-jour-des-comptes-par-utilisateur", 1, TimeSpan.FromMinutes(1));

    // Mots de passe redemandés dans une session (changement de mot de passe ou d'adresse, double authentification, suppression,
    // téléchargement) : 10 vérifications par heure et par compte, toutes ces actions ensemble. Ils ne comptent pas pour le blocage
    // du compte (SS §2), mais une session volée ne peut pas non plus essayer des mots de passe sans fin, même depuis plusieurs
    // adresses IP.
    public static readonly AttemptLimit PasswordCheckPerAccount = new AttemptLimit("mot-de-passe-redemande-par-compte", 10, TimeSpan.FromHours(1));
}
