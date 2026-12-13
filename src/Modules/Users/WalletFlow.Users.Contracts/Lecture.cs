namespace WalletFlow.Users.Contracts;

// Coordonnées d'envoi d'un utilisateur (RG-ALE-08).
public sealed record ContactUtilisateur(string Email, bool AlertesEmail);

// Lecture des coordonnées de l'utilisateur courant, pour les autres modules.
public interface ILecteurContacts
{
    // Coordonnées de l'utilisateur courant, ou null si son profil n'existe plus.
    Task<ContactUtilisateur?> LireAsync(CancellationToken annulation);
}
