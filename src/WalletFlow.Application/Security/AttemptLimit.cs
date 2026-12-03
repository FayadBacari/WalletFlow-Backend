namespace WalletFlow.Application.Security;

// Une limite de débit (SS §6) : son nom, qui sépare ses compteurs de ceux des autres limites, le nombre d'essais permis, et la
// fenêtre glissante où ils comptent.
public sealed record AttemptLimit(string Name, int Maximum, TimeSpan Window);

// Les limites que les cas d'utilisation comptent eux-mêmes, en plus de celles des routes (SS §6). Chacune compte en base : toutes
// les instances de l'API partagent ses compteurs, et un redémarrage ne les remet pas à zéro.
public static class AttemptLimits
{
    // Téléchargement des données : 3 essais par heure et par utilisateur, bons ou mauvais.
    public static readonly AttemptLimit DataExportPerUser = new AttemptLimit("telechargement-par-utilisateur", 3, TimeSpan.FromHours(1));

    // Mise à jour des comptes : 1 par minute et par utilisateur.
    public static readonly AttemptLimit BankUpdatePerUser = new AttemptLimit("mise-a-jour-des-comptes-par-utilisateur", 1, TimeSpan.FromMinutes(1));
}
