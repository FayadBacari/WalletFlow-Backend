namespace WalletFlow.Application.Security;

// Un jeton tout juste créé : le jeton part dans un lien d'e-mail ou dans l'état d'une autorisation bancaire, seule son empreinte
// va en base (SS §2).
public record GeneratedSecureToken(string Token, string Hash);
