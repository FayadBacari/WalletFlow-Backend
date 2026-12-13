namespace WalletFlow.BuildingBlocks.Application;

// Message traité pour le compte d'un utilisateur : son gestionnaire s'exécute avec l'identité de cet
// utilisateur (filtres et RLS), jamais avec des droits élargis.
public interface IMessageUtilisateur
{
    Guid IdUtilisateur { get; }
}

// Message de traitement système (répartition, purge) : son gestionnaire n'agit pour aucun utilisateur précis
// et passe par la source de données système.
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class MessageSystemeAttribute : Attribute;
