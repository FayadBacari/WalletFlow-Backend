namespace WalletFlow.Domain.UsersAndSecurity;

// L'acceptation des conditions générales d'utilisation, donnée à l'inscription : la version acceptée et sa date (CGU). La version
// acceptée comprend la confirmation d'avoir au moins 18 ans, que les CGU demandent.
public sealed class TermsAcceptance
{
    // Longueur la plus grande d'une version des CGU, comme la colonne version_cgu_acceptee.
    public const int MaximumVersionLength = 20;

    // Reçoit la version acceptée, qui n'est jamais vide, et sa date (UTC).
    public TermsAcceptance(string version, DateTime acceptedAt)
    {
        Version = EntityChecks.RequireText(version, MaximumVersionLength, nameof(version));
        AcceptedAt = acceptedAt;
    }

    public string Version { get; }

    public DateTime AcceptedAt { get; }
}
