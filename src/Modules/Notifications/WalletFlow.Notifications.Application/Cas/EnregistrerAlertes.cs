using WalletFlow.Banking.Contracts;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Notifications.Application.Ports;
using WalletFlow.Notifications.Domain;
using WalletFlow.Subscriptions.Contracts;
using WalletFlow.Users.Contracts;

namespace WalletFlow.Notifications.Application.Cas;

// Événements des autres modules transformés en alertes, une par événement (RG-ALE-01, RG-ALE-02, RG-ALE-05,
// RG-ALE-06), puis e-mail demandé dans la même transaction (RG-ALE-08).
// Une alerte n'est créée que si son utilisateur et son sujet existent encore, vérifiés sous le verrou des
// alertes de l'utilisateur : une suppression concurrente (compte, abonnement, connexion) est donc soit vue ici,
// soit faite après et emporte l'alerte.
public sealed class EnregistrerAlertes(
    IDepotNotifications depot,
    IUniteDeTravailNotifications unite,
    ILecteurContacts contacts,
    IAbonnements abonnements,
    IConnexionsBancaires connexions,
    IUtilisateurCourant utilisateur,
    TimeProvider horloge)
{
    // Prélèvement en double.
    public Task ExecuterAsync(DoublonDetecte e, CancellationToken annulation) =>
        EnregistrerAsync(
            () => abonnements.ExisteAsync(e.IdAbonnement, annulation),
            (id, maintenant) => Devise.TryDepuis(e.Devise, out var devise)
                ? Alerte.Doublon(id, utilisateur.Id, e.IdAbonnement, e.NomAbonnement, new Debit(e.IdPaiementPrecedent, e.DatePrecedente, e.MontantPrecedent), new Debit(e.IdPaiement, e.Date, e.Montant), devise, maintenant)
                : null,
            annulation);

    // Hausse de prix.
    public Task ExecuterAsync(HausseDePrixDetectee e, CancellationToken annulation) =>
        EnregistrerAsync(
            () => abonnements.ExisteAsync(e.IdAbonnement, annulation),
            (id, maintenant) => Devise.TryDepuis(e.Devise, out var devise) && e.Montant > e.MontantPrecedent
                ? Alerte.Hausse(id, utilisateur.Id, e.IdAbonnement, e.NomAbonnement, e.MontantPrecedent, new Debit(e.IdPaiement, e.Date, e.Montant), devise, maintenant)
                : null,
            annulation);

    // Consentement bientôt expiré.
    public Task ExecuterAsync(ConsentementBientotExpire e, CancellationToken annulation) =>
        ConnexionAsync(TypeAlerte.ConsentementBientotExpire, e.IdConnexion, e.NomBanque, e.FinConsentement, annulation);

    // Consentement expiré.
    public Task ExecuterAsync(ConsentementExpire e, CancellationToken annulation) =>
        ConnexionAsync(TypeAlerte.ConsentementExpire, e.IdConnexion, e.NomBanque, e.FinConsentement, annulation);

    // Connexion en erreur.
    public Task ExecuterAsync(ConnexionEnErreur e, CancellationToken annulation) =>
        ConnexionAsync(TypeAlerte.ConnexionEnErreur, e.IdConnexion, e.NomBanque, e.Le, annulation);

    // Alerte d'une connexion.
    private Task ConnexionAsync(TypeAlerte type, Guid idConnexion, string nomBanque, DateOnly date, CancellationToken annulation) =>
        EnregistrerAsync(
            () => connexions.ExisteAsync(idConnexion, annulation),
            (id, maintenant) => Alerte.Connexion(id, utilisateur.Id, type, idConnexion, nomBanque, date, maintenant),
            annulation);

    // Crée l'alerte et demande son e-mail si l'utilisateur et le sujet existent et si l'événement est nouveau.
    private async Task EnregistrerAsync(Func<Task<bool>> sujetExiste, Func<Guid, DateTimeOffset, Alerte?> creer, CancellationToken annulation)
    {
        await depot.VerrouillerAsync(annulation);
        if (await contacts.LireAsync(annulation) is null || !await sujetExiste())
        {
            return;
        }

        var alerte = creer(Identifiants.Nouveau(horloge), horloge.GetUtcNow());
        if (alerte is not null && await depot.AjouterSiNouvelleAsync(alerte, annulation))
        {
            await unite.PublierAsync(new EmailAlerteDemande(utilisateur.Id.Valeur, alerte.IdAlerte));
        }

        await unite.ValiderAsync(annulation);
    }
}

// Sujets supprimés : leurs alertes partent avec eux.
public sealed class OublierAlertes(IDepotNotifications depot, IUniteDeTravailNotifications unite)
{
    // Abonnements supprimés.
    public async Task ExecuterAsync(AbonnementsSupprimes e, CancellationToken annulation)
    {
        await depot.VerrouillerAsync(annulation);
        await depot.SupprimerParAbonnementsAsync(e.IdAbonnements, annulation);
        await unite.ValiderAsync(annulation);
    }

    // Connexion supprimée.
    public async Task ExecuterAsync(ConnexionSupprimee e, CancellationToken annulation)
    {
        await depot.VerrouillerAsync(annulation);
        await depot.SupprimerParConnexionAsync(e.IdConnexion, annulation);
        await unite.ValiderAsync(annulation);
    }
}
