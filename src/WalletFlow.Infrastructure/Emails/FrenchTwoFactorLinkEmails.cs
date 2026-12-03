using WalletFlow.Application.Emails;
using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Infrastructure.Emails;

// Le texte, en français, de l'e-mail du lien du support qui désactive la double authentification (GR Auth, SS §2).
public class FrenchTwoFactorLinkEmails : ITwoFactorLinkEmails
{
    // Crée l'e-mail du lien qui désactive la double authentification, que le support fait envoyer à l'adresse du compte.
    // Il dit ce que le lien demande et quand il ne marche pas : le mot de passe, 7 jours sans changement, 5 essais (SS §2).
    public EmailMessage CreateTwoFactorDeactivationLinkEmail(string recipient, string deactivationLink, string supportPageAddress)
    {
        var body = $"""
            Bonjour,

            À ta demande, le support de WalletFlow t'envoie ce lien pour désactiver la double authentification de ton compte. Ouvre-le, puis saisis ton mot de passe :
            {deactivationLink}

            Ce lien est valable {FrenchDurations.Write(EmailTokenValidityDurations.TwoFactorDeactivationLink)} et ne sert qu'une seule fois. Il ne marche pas si ton mot de passe a changé il y a moins de 7 jours, et 5 mauvais mots de passe l'annulent. Désactiver la double authentification ferme toutes les sessions de ton compte.

            Si tu n'as rien demandé au support, ignore ce message : sans le mot de passe du compte, ce lien ne change rien. Écris aussi au support de WalletFlow :
            {supportPageAddress}
            """;

        return new EmailMessage(recipient, "Désactive la double authentification de ton compte WalletFlow", body);
    }
}
