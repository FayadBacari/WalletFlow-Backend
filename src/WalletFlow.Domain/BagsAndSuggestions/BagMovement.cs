namespace WalletFlow.Domain.BagsAndSuggestions;

// Déplacement d'argent vers un sac, d'un sac à un autre, ou d'un sac vers l'argent disponible.
// Correspond à la table mouvement_sac du MPD (DD §7.2). Les dates sont en UTC.
public class BagMovement
{
    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Le code de l'application crée un mouvement par le constructeur public, qui vérifie chaque règle.
    internal BagMovement()
    {
    }

    // Crée un déplacement de ce montant à cette date. Un côté vide est l'argent disponible : au moins un côté est un sac, et les
    // deux côtés diffèrent (DD §7.2). Le montant d'une suggestion acceptée part toujours de l'argent disponible.
    public BagMovement(int amountInCents, DateTime movedAt, Guid? sourceBagId, Guid? destinationBagId, Guid? savingsSuggestionId = null)
    {
        if (!BagRules.IsAmountValid(amountInCents))
        {
            throw new ArgumentException("Le montant du mouvement est hors des limites.", nameof(amountInCents));
        }

        if ((sourceBagId == null && destinationBagId == null) || sourceBagId == destinationBagId)
        {
            throw new ArgumentException("Un mouvement relie un sac à un autre sac ou à l'argent disponible.", nameof(destinationBagId));
        }

        if (savingsSuggestionId != null && sourceBagId != null)
        {
            throw new ArgumentException("Le montant d'une suggestion part de l'argent disponible.", nameof(sourceBagId));
        }

        AmountInCents = amountInCents;
        MovedAt = movedAt;
        SourceBagId = EntityChecks.RequireOptionalId(sourceBagId, nameof(sourceBagId));
        DestinationBagId = EntityChecks.RequireOptionalId(destinationBagId, nameof(destinationBagId));
        SavingsSuggestionId = EntityChecks.RequireOptionalId(savingsSuggestionId, nameof(savingsSuggestionId));
    }

    // id_mouvement
    public Guid Id { get; internal init; } = Guid.NewGuid();

    // montant_mouvement : en centimes, toujours positif.
    public int AmountInCents { get; internal init; }

    // date_mouvement : donnée par l'horloge de l'application, jamais par celle de la machine, pour que les tests la maîtrisent.
    public DateTime MovedAt { get; internal init; }

    // id_sac_depart : vide quand l'argent vient de l'argent disponible.
    public Guid? SourceBagId { get; internal init; }

    // id_sac_arrivee : vide quand l'argent retourne dans l'argent disponible.
    public Guid? DestinationBagId { get; internal init; }

    // id_suggestion : la suggestion acceptée qui a créé ce mouvement, s'il y en a une.
    public Guid? SavingsSuggestionId { get; internal init; }
}
