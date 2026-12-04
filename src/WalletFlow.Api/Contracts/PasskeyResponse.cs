namespace WalletFlow.Api.Contracts;

// Une passkey du compte : son identifiant, pour la retirer, son nom, s'il en a un, et sa date d'ajout, en UTC.
public record PasskeyResponse(Guid Id, string? Label, DateTime CreatedAt);
