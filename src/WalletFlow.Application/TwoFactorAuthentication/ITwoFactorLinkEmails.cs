using WalletFlow.Application.Emails;

namespace WalletFlow.Application.TwoFactorAuthentication;

// Le texte de l'e-mail du lien que le support fait envoyer pour désactiver la double authentification d'un compte Keycloak (GR
// Auth, SS §2). Implémenté dans la couche Infrastructure.
public interface ITwoFactorLinkEmails
{
    // Crée l'e-mail du lien, qui finit par l'adresse de la page de support.
    EmailMessage CreateTwoFactorDeactivationLinkEmail(string recipient, string deactivationLink, string supportPageAddress);
}
