namespace WalletFlow.BuildingBlocks.Valeurs;

// Identifiant interne d'un utilisateur, typé pour ne jamais être confondu avec un autre identifiant.
public readonly record struct IdUtilisateur(Guid Valeur)
{
    // Texte de l'identifiant, tel que posé dans app.utilisateur_id pour la RLS.
    public override string ToString() => Valeur.ToString("D");
}
