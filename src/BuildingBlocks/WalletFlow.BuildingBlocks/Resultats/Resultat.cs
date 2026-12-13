namespace WalletFlow.BuildingBlocks.Resultats;

// Issue d'une opération sans valeur : succès ou erreur.
public class Resultat
{
    private static readonly Resultat SuccesUnique = new(null);

    protected Resultat(Erreur? erreur) => Erreur = erreur;

    public Erreur? Erreur { get; }

    public bool EstSucces => Erreur is null;

    // Succès sans valeur.
    public static Resultat Succes() => SuccesUnique;

    // Échec portant son erreur.
    public static Resultat Echec(Erreur erreur) => new(erreur);

    // Conversion implicite pour écrire « return Erreur.Conflit(...) ».
    public static implicit operator Resultat(Erreur erreur) => Echec(erreur);
}

// Issue d'une opération qui produit une valeur en cas de succès.
public sealed class Resultat<T> : Resultat
{
    private readonly T? _valeur;

    private Resultat(T valeur)
        : base(null) => _valeur = valeur;

    private Resultat(Erreur erreur)
        : base(erreur)
    {
    }

    // Valeur du succès ; lire la valeur d'un échec est une erreur de programmation.
    public T Valeur => EstSucces
        ? _valeur!
        : throw new InvalidOperationException("Un résultat en échec n'a pas de valeur.");

    // Succès portant sa valeur.
    public static Resultat<T> Succes(T valeur) => new(valeur);

    // Échec portant son erreur.
    public static new Resultat<T> Echec(Erreur erreur) => new(erreur);

    // Conversion implicite depuis une valeur.
    public static implicit operator Resultat<T>(T valeur) => Succes(valeur);

    // Conversion implicite depuis une erreur.
    public static implicit operator Resultat<T>(Erreur erreur) => Echec(erreur);
}
