using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MimeKit;

namespace WalletFlow.IntegrationTests.Infrastructure;

// Serveur SMTP minimal, sur la seule machine locale : garde les e-mails que Keycloak envoie.
public sealed class CapteurCourriels : IAsyncDisposable
{
    private readonly ConcurrentQueue<MimeMessage> _recus = new();
    private readonly CancellationTokenSource _arret = new();
    private readonly TcpListener _ecoute;
    private readonly Task _accueil;

    // Écoute dès la création.
    public CapteurCourriels(int port)
    {
        _ecoute = new TcpListener(IPAddress.Loopback, port);
        _ecoute.Start();
        _accueil = AccueillirAsync();
    }

    // E-mails reçus à une adresse, dans l'ordre d'arrivée.
    public IReadOnlyList<MimeMessage> Pour(string adresse) =>
        _recus.Where(m => m.To.Mailboxes.Any(b => string.Equals(b.Address, adresse, StringComparison.OrdinalIgnoreCase))).ToList();

    // Arrête l'écoute et attend la fin des échanges en cours.
    public async ValueTask DisposeAsync()
    {
        await _arret.CancelAsync();
        _ecoute.Dispose();
        await _accueil;
        _arret.Dispose();
    }

    // Reçoit les connexions une par une : Keycloak en ouvre une par e-mail.
    private async Task AccueillirAsync()
    {
        while (!_arret.IsCancellationRequested)
        {
            try
            {
                using var client = await _ecoute.AcceptTcpClientAsync(_arret.Token);
                await DialoguerAsync(client.GetStream(), _arret.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or SocketException)
            {
                // Arrêt demandé, ou client parti au milieu de l'échange : l'e-mail manquera au test qui l'attend.
            }
        }
    }

    // Échange SMTP : accepte tout, garde le message.
    private async Task DialoguerAsync(NetworkStream flux, CancellationToken annulation)
    {
        using var lecteur = new StreamReader(flux, Encoding.Latin1);
        await using var redacteur = new StreamWriter(flux, Encoding.Latin1) { NewLine = "\r\n", AutoFlush = true };
        await redacteur.WriteLineAsync("220 capteur".AsMemory(), annulation);
        while (await lecteur.ReadLineAsync(annulation) is { } ligne)
        {
            if (ligne.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
            {
                await redacteur.WriteLineAsync("354 message".AsMemory(), annulation);
                _recus.Enqueue(await LireMessageAsync(lecteur, annulation));
                await redacteur.WriteLineAsync("250 garde".AsMemory(), annulation);
            }
            else if (ligne.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
            {
                await redacteur.WriteLineAsync("221 fin".AsMemory(), annulation);
                return;
            }
            else
            {
                await redacteur.WriteLineAsync("250 ok".AsMemory(), annulation);
            }
        }
    }

    // Corps du message, jusqu'à la ligne « . » ; un point doublé en début de ligne est ramené à un seul (RFC 5321).
    private static async Task<MimeMessage> LireMessageAsync(StreamReader lecteur, CancellationToken annulation)
    {
        using var contenu = new MemoryStream();
        while (await lecteur.ReadLineAsync(annulation) is { } ligne && !string.Equals(ligne, ".", StringComparison.Ordinal))
        {
            var texte = ligne.StartsWith("..", StringComparison.Ordinal) ? ligne[1..] : ligne;
            await contenu.WriteAsync(Encoding.Latin1.GetBytes(texte + "\r\n"), annulation);
        }

        contenu.Position = 0;
        return await MimeMessage.LoadAsync(contenu, annulation);
    }
}
