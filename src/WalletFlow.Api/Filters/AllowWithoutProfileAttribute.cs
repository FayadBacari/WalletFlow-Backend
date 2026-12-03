namespace WalletFlow.Api.Filters;

// Ouvre une route à un compte Keycloak qui n'a pas encore son profil WalletFlow : seule la création du profil s'en sert
// (voir ProfileRequiredFilter).
[AttributeUsage(AttributeTargets.Method)]
public sealed class AllowWithoutProfileAttribute : Attribute
{
}
