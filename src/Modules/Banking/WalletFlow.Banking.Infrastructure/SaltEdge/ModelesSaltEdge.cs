using System.Text.Json;

namespace WalletFlow.Banking.Infrastructure.SaltEdge;

// Formats JSON de Salt Edge v6, limités aux champs utiles : soldes, IBAN, titulaire et autres champs
// sensibles ne sont jamais lus (RG-CNX-01, §5). Les montants sont lus en décimal exact depuis le texte JSON.
internal static class ModelesSaltEdge
{
    // Noms des champs en snake_case, comme l'API.
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
}

internal sealed record Enveloppe<T>(T Data, MetaPage? Meta);

internal sealed record MetaPage(string? NextId);

internal sealed record ClientCree(string CustomerId);

internal sealed record SessionCree(string ConnectUrl, DateTimeOffset ExpiresAt);

internal sealed record TentativeSaltEdge(bool? Finished, DateTimeOffset? SuccessAt, DateTimeOffset? FailAt);

internal sealed record ConnexionSaltEdge(
    string Id,
    string CustomerId,
    string ProviderCode,
    string? ProviderName,
    string Status,
    DateTimeOffset? NextRefreshPossibleAt,
    string? LastConsentId,
    TentativeSaltEdge? LastAttempt);

internal sealed record ConsentementSaltEdge(string Status, DateTimeOffset? ExpiresAt);

internal sealed record CompteSaltEdge(string Id, string Name, string? Nature, string CurrencyCode);

internal sealed record ExtraTransactionSaltEdge(
    string? MerchantId,
    string? Mcc,
    decimal? OriginalAmount,
    string? OriginalCurrencyCode);

internal sealed record TransactionSaltEdge(
    string Id,
    bool Duplicated,
    string Status,
    DateOnly MadeOn,
    decimal Amount,
    string CurrencyCode,
    string? Description,
    string? Category,
    ExtraTransactionSaltEdge? Extra);
