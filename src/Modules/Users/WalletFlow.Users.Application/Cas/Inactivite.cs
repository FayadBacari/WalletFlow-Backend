using WalletFlow.BuildingBlocks.Application;
using WalletFlow.Users.Application.Ports;
using WalletFlow.Users.Contracts;

namespace WalletFlow.Users.Application.Cas;

// Ce qu'a fait un passage du traitement : messages déposés, et comptes nouvellement marqués pour suppression.
public sealed record BilanInactivite(int Messages, IReadOnlyList<Guid> SuppressionsDemandees);

// Comptes inactifs (RG-RGPD-04) : prévenir 30 jours avant, puis supprimer au bout de 24 mois sans connexion.
// Reprend aussi les suppressions demandées qui n'ont pas abouti (RG-RGPD-02).
public sealed class TraiterInactivite(IRegistreUtilisateurs registre, IPublicateurMessages publicateur, TimeProvider horloge)
{
    private const int MoisAvantSuppression = 24;
    private const int JoursDePreavis = 30;

    // Prévient, marque et supprime, puis relance ; renvoie le bilan du passage.
    public async Task<BilanInactivite> ExecuterAsync(CancellationToken annulation)
    {
        var maintenant = horloge.GetUtcNow();
        var limiteSuppression = maintenant.AddMonths(-MoisAvantSuppression);
        var limitePreavis = limiteSuppression.AddDays(JoursDePreavis);
        var nombre = 0;

        foreach (var id in await registre.LireAPrevenirAsync(limitePreavis, annulation))
        {
            // Le message part avant la marque : au pire l'utilisateur est prévenu deux fois, jamais zéro.
            await publicateur.PublierAsync(new InactiviteSignalee(id, DateOnly.FromDateTime(maintenant.AddDays(JoursDePreavis).UtcDateTime)));
            await registre.MarquerPrevenuAsync(id, maintenant, annulation);
            nombre++;
        }

        // La marque précède le message : la suppression ne dépend plus d'une écriture faite au nom de l'utilisateur,
        // et une marque posée sans message est relancée par la reprise des suppressions en souffrance.
        var demandees = new List<Guid>();
        foreach (var id in await registre.LireASupprimerAsync(limiteSuppression, maintenant.AddDays(-JoursDePreavis), annulation))
        {
            if (await registre.MarquerSuppressionAsync(id, maintenant, annulation))
            {
                demandees.Add(id);
                await publicateur.PublierAsync(new SuppressionCompteDemandee(id));
                nombre++;
            }
        }

        foreach (var id in (await registre.LireSuppressionsEnSouffranceAsync(maintenant.AddDays(-1), annulation)).Except(demandees))
        {
            await publicateur.PublierAsync(new SuppressionCompteDemandee(id));
            nombre++;
        }

        return new BilanInactivite(nombre, demandees);
    }
}
