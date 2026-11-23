using System.Net;

namespace WalletFlow.Application.AccountSettings;

// L'identité vérifiée avant une action sensible (voir AccountIdentityCheckingService) : le compte tel qu'il était au moment de la
// vérification, le code reconnu s'il y en a un, et l'adresse IP de la requête. L'enregistrement de l'action contrôle que le mot
// de passe et le secret de double authentification sont toujours ceux-là : un changement passé entre-temps la fait refuser.
public sealed class CheckedIdentity
{
    public required Guid UserId { get; init; }
    public required string CheckedPasswordHash { get; init; }
    public required string? CheckedTotpSecret { get; init; }
    public required bool IsTwoFactorEnabled { get; init; }
    public required IPAddress? IpAddress { get; init; }

    // Le code de secours reconnu, s'il y en a un : il ne sera marqué utilisé qu'avec les autres changements.
    public Guid? BackupCodeId { get; init; }

    // Le pas de temps du code de l'application reconnu, s'il y en a un : il ne sera noté utilisé qu'avec les autres changements.
    public long? AuthenticatorStep { get; init; }

    // Vrai si un code a servi : son usage doit être enregistré avec l'action.
    public bool UsesCode => BackupCodeId != null || AuthenticatorStep != null;
}
