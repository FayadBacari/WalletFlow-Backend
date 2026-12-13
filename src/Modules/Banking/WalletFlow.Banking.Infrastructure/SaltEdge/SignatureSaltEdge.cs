using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Banking.Infrastructure.SaltEdge;

// Ajoute à chaque requête les identifiants de l'application et, si une clé privée est configurée, la signature
// exigée par Salt Edge : base64(RSA-SHA256("Expires-at|MÉTHODE|URL complète|corps")).
public sealed class SignatureSaltEdge(IOptions<OptionsSaltEdge> options, TimeProvider horloge) : DelegatingHandler
{
    // Durée de validité d'une requête signée.
    private static readonly TimeSpan Validite = TimeSpan.FromMinutes(1);

    // Signe puis envoie la requête.
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var reglages = options.Value;
        if (string.IsNullOrEmpty(reglages.AppId) || string.IsNullOrEmpty(reglages.Secret))
        {
            throw new ServiceExterneIndisponibleException("Salt Edge n'est pas configuré (SaltEdge:AppId et SaltEdge:Secret).");
        }

        request.Headers.Add("App-id", reglages.AppId);
        request.Headers.Add("Secret", reglages.Secret);
        if (!string.IsNullOrEmpty(reglages.CleSignaturePrivee))
        {
            var expiration = horloge.GetUtcNow().Add(Validite).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var corps = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var texte = string.Join('|', expiration, request.Method.Method.ToUpperInvariant(), request.RequestUri!.AbsoluteUri, corps);
            using var rsa = RSA.Create();
            rsa.ImportFromPem(reglages.CleSignaturePrivee);
#pragma warning disable S5542 // Salt Edge impose RSA-SHA256 avec le remplissage PKCS#1 v1.5 pour ses signatures.
            var signature = rsa.SignData(Encoding.UTF8.GetBytes(texte), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
#pragma warning restore S5542
            request.Headers.Add("Expires-at", expiration);
            request.Headers.Add("Signature", Convert.ToBase64String(signature));
        }

        return await base.SendAsync(request, cancellationToken);
    }

    // Vrai si la signature d'un callback est celle de Salt Edge : RSA-SHA256("adresse du callback|corps").
    public static bool CallbackAuthentique(string? clePubliquePem, string adresse, string corps, string? signatureBase64)
    {
        if (string.IsNullOrEmpty(clePubliquePem) || string.IsNullOrEmpty(signatureBase64))
        {
            return false;
        }

        var signature = new byte[signatureBase64.Length];
        if (!Convert.TryFromBase64String(signatureBase64, signature, out var longueur))
        {
            return false;
        }

        using var rsa = RSA.Create();
        rsa.ImportFromPem(clePubliquePem);
#pragma warning disable S5542 // Salt Edge impose RSA-SHA256 avec le remplissage PKCS#1 v1.5 pour ses signatures.
        return rsa.VerifyData(
            Encoding.UTF8.GetBytes(adresse + "|" + corps),
            signature.AsSpan(0, longueur),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
#pragma warning restore S5542
    }
}
