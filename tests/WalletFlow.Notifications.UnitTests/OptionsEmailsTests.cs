using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using Shouldly;
using WalletFlow.Notifications.Application.Ports;
using WalletFlow.Notifications.Infrastructure.Emails;

namespace WalletFlow.Notifications.UnitTests;

// Configuration de l'envoi des e-mails : aucune configuration incomplète ne passe le démarrage ; une adresse
// illisible est signalée comme telle, pour que l'e-mail soit abandonné au lieu d'être repris.
public sealed class OptionsEmailsTests
{
    [Theory]
    [InlineData("Development", ModeEnvoi.Dossier, null, true)]
    [InlineData("Production", ModeEnvoi.Dossier, null, false)]
    [InlineData("Staging", ModeEnvoi.Dossier, null, false)]
    [InlineData("Production", ModeEnvoi.Smtp, null, false)]
    [InlineData("Production", ModeEnvoi.Smtp, "  ", false)]
    [InlineData("Production", ModeEnvoi.Smtp, "smtp.exemple.fr", true)]
    public void Le_mode_dossier_est_reserve_au_developpement_et_le_smtp_exige_un_serveur(string environnement, ModeEnvoi mode, string? hote, bool valide)
    {
        var validation = new ValidationOptionsEmails(new HostingEnvironment { EnvironmentName = environnement });

        var resultat = validation.Validate(null, new OptionsEmails { Mode = mode, Hote = hote, Expediteur = "alertes@exemple.fr" });

        resultat.Succeeded.ShouldBe(valide);
    }

    [Fact]
    public void Sans_configuration_le_mode_est_smtp_et_le_demarrage_echoue_faute_de_serveur()
    {
        var options = new OptionsEmails();

        options.Mode.ShouldBe(ModeEnvoi.Smtp);
        new ValidationOptionsEmails(new HostingEnvironment { EnvironmentName = "Production" }).Validate(null, options).Failed.ShouldBeTrue();
    }

    [Theory]
    [InlineData("utilisateur", null)]
    [InlineData(null, "mot-de-passe")]
    public void L_utilisateur_et_le_mot_de_passe_smtp_vont_ensemble(string? utilisateur, string? motDePasse)
    {
        var options = new OptionsEmails { Mode = ModeEnvoi.Smtp, Hote = "smtp.exemple.fr", Utilisateur = utilisateur, MotDePasse = motDePasse };

        new ValidationOptionsEmails(new HostingEnvironment { EnvironmentName = "Production" }).Validate(null, options).Failed.ShouldBeTrue();
    }

    [Theory]
    [InlineData("pas-une-adresse")]
    [InlineData("")]
    [InlineData("a@b@c")]
    public async Task Une_adresse_illisible_est_signalee_comme_telle(string destinataire)
    {
        var dossier = Directory.CreateTempSubdirectory("walletflow-emails-");
        try
        {
            var envoi = Envoi(dossier.FullName);

            await Should.ThrowAsync<AdresseEmailInvalideException>(() => envoi.EnvoyerAsync(new EmailSortant(destinataire, "Sujet", "Corps"), TestContext.Current.CancellationToken));
            await envoi.EnvoyerAsync(new EmailSortant("utilisateur@exemple.fr", "Sujet", "Corps"), TestContext.Current.CancellationToken);
            dossier.GetFiles("*.eml").Length.ShouldBe(1);
        }
        finally
        {
            dossier.Delete(recursive: true);
        }
    }

    // Envoi dans un dossier, comme en développement.
    private static EnvoiDossier Envoi(string dossier) =>
        new(
            Options.Create(new OptionsEmails { Mode = ModeEnvoi.Dossier, Dossier = dossier, Expediteur = "alertes@exemple.fr" }),
            new HostingEnvironment { EnvironmentName = "Development", ContentRootPath = dossier },
            TimeProvider.System);
}
