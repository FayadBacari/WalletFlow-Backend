namespace WalletFlow.Api.Contracts;

// La réponse d'une demande de suppression : le message, et le jour de Paris où le compte sera effacé (GR Suppression).
public record AccountDeletionResponse(string Message, DateOnly ErasureDate);
