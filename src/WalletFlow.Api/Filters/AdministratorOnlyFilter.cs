using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Contracts;
using WalletFlow.Application.Administration;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Security;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Api.Filters;

// Réserve une route à l'administrateur (GR Admin, SS §4 et §8). Il passe avant la lecture de la requête, après le jeton : une
// requête sans jeton valable est déjà refusée (401) par la règle commune à toutes les routes (voir Program.cs). Le rôle est relu
// en base, et la double authentification chez Keycloak, à chaque requête. Un utilisateur qui n'est pas administrateur reçoit
// « interdit » (403), et son essai est noté au journal comme un accès refusé (SS §11). Un administrateur sans double
// authentification reçoit aussi 403, avec ce qu'il doit faire : ce n'est pas une tentative d'accès, rien n'est noté. Un jeton né
// d'une connexion plus ancienne que l'activation de la double authentification reçoit 401 avec la clé « reauthenticationRequired » :
// l'application relance la connexion de Keycloak, qui demande alors le code.
public class AdministratorOnlyFilter : IAsyncAuthorizationFilter
{
    // Rang du filtre : après ProfileRequiredFilter et InstallationRequiredFilter, qui refusent un jeton sans profil ou sans
    // installation enregistrée.
    public const int OrderAfterInstallationCheck = InstallationRequiredFilter.OrderAfterProfileCheck + 1;

    private readonly AdministratorAccessService accessService;
    private readonly SecurityJournalService securityJournal;
    private readonly ProblemDetailsFactory problemDetailsFactory;

    // Reçoit la vérification de l'administrateur, le journal de sécurité et le format des erreurs.
    public AdministratorOnlyFilter(
        AdministratorAccessService accessService,
        SecurityJournalService securityJournal,
        ProblemDetailsFactory problemDetailsFactory)
    {
        this.accessService = accessService;
        this.securityJournal = securityJournal;
        this.problemDetailsFactory = problemDetailsFactory;
    }

    // Laisse passer l'administrateur, et répond 403 à tout autre utilisateur (nom imposé par le framework).
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var userId = ProfileClaims.ReadUserId(context.HttpContext.User);
        if (KeycloakTokenChecks.ReadAuthenticationTime(context.HttpContext.User) is not DateTime loginAt)
        {
            context.Result = KeycloakTokenChecks.CreateReauthenticationAnswer(context.HttpContext, problemDetailsFactory);
            return;
        }

        AdministratorAccess access;
        try
        {
            access = await accessService.CheckAsync(userId, loginAt, context.HttpContext.RequestAborted);
        }
        catch (KeycloakUnavailableException)
        {
            // Un filtre d'autorisation passe avant les filtres d'exception : la panne de Keycloak reçoit ici son 503.
            context.Result = KeycloakUnavailableExceptionFilter.CreateAnswer(context.HttpContext, problemDetailsFactory);
            return;
        }

        if (access == AdministratorAccess.Granted)
        {
            return;
        }

        if (access == AdministratorAccess.LoginBeforeTwoFactor)
        {
            context.Result = KeycloakTokenChecks.CreateReauthenticationAnswer(context.HttpContext, problemDetailsFactory);
            return;
        }

        if (access == AdministratorAccess.NotAdministrator)
        {
            await securityJournal.SaveEventNowAsync(
                SecurityEventType.AccessDenied,
                SecurityEventResult.Failure,
                userId,
                context.HttpContext.Connection.RemoteIpAddress);
            context.Result = CreateForbiddenAnswer(context.HttpContext, ErrorMessages.AdministratorOnly);
            return;
        }

        context.Result = CreateForbiddenAnswer(context.HttpContext, ErrorMessages.AdministratorTwoFactorRequired);
    }

    // Donne la réponse 403 avec ce titre, au même format que les autres erreurs.
    private ObjectResult CreateForbiddenAnswer(HttpContext httpContext, string title)
    {
        var problem = problemDetailsFactory.CreateProblemDetails(httpContext, StatusCodes.Status403Forbidden, title);

        return new ObjectResult(problem) { StatusCode = StatusCodes.Status403Forbidden };
    }
}
