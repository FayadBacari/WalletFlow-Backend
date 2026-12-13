using WalletFlow.Banking.Application.Ports;
using WalletFlow.Banking.Contracts;
using WalletFlow.Banking.Domain;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Banking.Application.Cas;

// Vérification quotidienne d'une connexion : préavis et fin du consentement (RG-CNX-07, RG-ALE-05), puis
// lecture des nouveaux paiements si elle n'est pas expirée (RG-SYN-02).
public sealed class VerifierConnexion(
    IDepotBanking depot,
    IUniteDeTravailBanking unite,
    SynchroniserConnexion synchronisation,
    TimeProvider horloge)
{
    // Vérifie la connexion, puis la synchronise.
    public async Task<ResultatSynchro?> ExecuterAsync(Guid idConnexion, CancellationToken annulation)
    {
        var connexion = await depot.LireConnexionAsync(idConnexion, annulation);
        if (connexion is null)
        {
            return null;
        }

        var maintenant = horloge.GetUtcNow();
        var fin = DatesParis.Jour(connexion.FinConsentement);
        if (connexion.ConsentementBientotFini(maintenant))
        {
            await unite.PublierAsync(new ConsentementBientotExpire(connexion.IdUtilisateur.Valeur, idConnexion, connexion.NomBanque, fin));
        }

        if (connexion.FinConsentement <= maintenant && connexion.ExpirerConsentement())
        {
            await unite.PublierAsync(new ConsentementExpire(connexion.IdUtilisateur.Valeur, idConnexion, connexion.NomBanque, fin));
        }

        await unite.ValiderAsync(annulation);
        return connexion.Etat == EtatConnexion.ConsentementExpire
            ? new ResultatSynchro(IssueSynchro.Expiree, idConnexion)
            : await synchronisation.ExecuterAsync(connexion.IdentifiantFournisseur, annulation);
    }
}
