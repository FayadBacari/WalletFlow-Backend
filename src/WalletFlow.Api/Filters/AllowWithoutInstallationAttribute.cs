namespace WalletFlow.Api.Filters;

// Ouvre une route à un compte Keycloak dont l'installation n'est pas encore enregistrée : seul son enregistrement s'en sert
// (voir InstallationRequiredFilter).
[AttributeUsage(AttributeTargets.Method)]
public sealed class AllowWithoutInstallationAttribute : Attribute
{
}
