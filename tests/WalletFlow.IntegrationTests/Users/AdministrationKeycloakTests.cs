using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.Users.Infrastructure.Keycloak;

namespace WalletFlow.IntegrationTests.Users;

// Lecture d'un compte par l'API d'administration : une panne n'est jamais prise pour un compte supprimé.
public sealed class AdministrationKeycloakTests
{
    private const string Compte = "0197a1b2-0000-7000-8000-000000000001";

    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public async Task Keycloak_dit_si_le_compte_existe(HttpStatusCode statut, bool existe)
    {
        using var transport = new FauxTransport(HttpStatusCode.OK, statut);
        (await LireAsync(transport, Compte)).ShouldBe(existe);
        transport.Requetes.ShouldBe(["POST /realms/walletflow/protocol/openid-connect/token", "GET /admin/realms/walletflow/users/" + Compte]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.OK, HttpStatusCode.InternalServerError)]
    [InlineData(null, HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.OK, null)]
    public async Task Un_refus_ou_une_panne_n_est_pas_une_absence(HttpStatusCode? jeton, HttpStatusCode? compte)
    {
        using var transport = new FauxTransport(jeton, compte);
        await Should.ThrowAsync<ServiceExterneIndisponibleException>(() => LireAsync(transport, Compte));
    }

    [Fact]
    public async Task Un_identifiant_qui_n_est_pas_de_Keycloak_n_est_pas_envoye()
    {
        using var transport = new FauxTransport(HttpStatusCode.OK, HttpStatusCode.OK);
        (await LireAsync(transport, "../clients")).ShouldBeFalse();
        transport.Requetes.ShouldBeEmpty();
    }

    // Interroge un faux Keycloak.
    private async Task<bool> LireAsync(FauxTransport transport, string sub)
    {
        using var http = new HttpClient(transport, disposeHandler: false);
        var options = Options.Create(new OptionsKeycloak
        {
            Autorite = "https://auth.walletflow.test/realms/walletflow",
            ClientAdministration = "walletflow-api-admin",
            SecretAdministration = "secret-de-test",
        });
        return await new AdministrationKeycloak(http, options, NullLogger<AdministrationKeycloak>.Instance).CompteExisteAsync(sub, _annulation);
    }

    // Répond au point de jetons puis à la lecture du compte ; null : la connexion échoue.
    private sealed class FauxTransport(HttpStatusCode? jeton, HttpStatusCode? compte) : HttpMessageHandler
    {
        private readonly List<string> _requetes = [];

        public IReadOnlyList<string> Requetes => _requetes;

        // Note la requête et donne la réponse prévue.
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requetes.Add(request.Method.Method + " " + request.RequestUri!.AbsolutePath);
            var statut = (request.Method == HttpMethod.Post ? jeton : compte) ?? throw new HttpRequestException("Connexion refusée.");
            return Task.FromResult(new HttpResponseMessage(statut)
            {
                Content = new StringContent("{\"access_token\":\"jeton\"}", Encoding.UTF8, "application/json"),
            });
        }
    }
}
