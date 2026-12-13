using Npgsql;

namespace WalletFlow.BuildingBlocks.Infrastructure.Persistance;

// Connexions de l'application : rôle walletflow_api, soumis à la Row Level Security (§4, §5).
public sealed class SourceDonneesApi(NpgsqlDataSource source) : IAsyncDisposable
{
    public NpgsqlDataSource Source { get; } = source;

    // Ferme les connexions du pool à l'arrêt.
    public ValueTask DisposeAsync() => Source.DisposeAsync();
}

// Connexions des traitements qui parcourent tous les utilisateurs : rôle walletflow_systeme (§4).
public sealed class SourceDonneesSysteme(NpgsqlDataSource source) : IAsyncDisposable
{
    public NpgsqlDataSource Source { get; } = source;

    // Ferme les connexions du pool à l'arrêt.
    public ValueTask DisposeAsync() => Source.DisposeAsync();
}
