namespace WalletFlow.Application.Emails;

// Un e-mail à envoyer : son destinataire, son objet et son texte. Une classe, et non un record : écrit dans un journal, il ne
// donne que son type, jamais l'adresse ni le texte, où se trouve souvent un lien à usage unique (SS §7).
public sealed class EmailMessage
{
    // Reçoit le destinataire, l'objet et le texte.
    public EmailMessage(string recipientAddress, string subject, string body)
    {
        RecipientAddress = recipientAddress;
        Subject = subject;
        Body = body;
    }

    public string RecipientAddress { get; }
    public string Subject { get; }
    public string Body { get; }
}
