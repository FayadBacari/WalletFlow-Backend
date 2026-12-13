namespace WalletFlow.BuildingBlocks.Application;

// Un service externe (fournisseur bancaire, Keycloak, serveur d'e-mail) n'a pas répondu correctement
// après les reprises : l'opération peut être retentée plus tard. Le message ne contient aucun détail technique.
public sealed class ServiceExterneIndisponibleException : Exception
{
    // Exception sans cause.
    public ServiceExterneIndisponibleException()
        : base("Service externe indisponible.")
    {
    }

    // Exception avec un message.
    public ServiceExterneIndisponibleException(string message)
        : base(message)
    {
    }

    // Exception avec un message et sa cause.
    public ServiceExterneIndisponibleException(string message, Exception cause)
        : base(message, cause)
    {
    }
}
