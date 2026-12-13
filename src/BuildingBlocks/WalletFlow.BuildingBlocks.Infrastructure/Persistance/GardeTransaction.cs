using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace WalletFlow.BuildingBlocks.Infrastructure.Persistance;

// Refuse toute requête EF exécutée hors transaction : sans transaction, l'utilisateur n'est pas posé
// pour la RLS. La base renverrait zéro ligne (refus par défaut) ; ici l'oubli devient une erreur visible.
public sealed class GardeTransaction : DbCommandInterceptor
{
    // Lecture synchrone.
    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Verifier(command);
        return result;
    }

    // Lecture asynchrone.
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Verifier(command);
        return ValueTask.FromResult(result);
    }

    // Écriture synchrone.
    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Verifier(command);
        return result;
    }

    // Écriture asynchrone.
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Verifier(command);
        return ValueTask.FromResult(result);
    }

    // Valeur unique synchrone.
    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Verifier(command);
        return result;
    }

    // Valeur unique asynchrone.
    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        Verifier(command);
        return ValueTask.FromResult(result);
    }

    // Lève une exception si la commande n'a pas de transaction.
    private static void Verifier(DbCommand command)
    {
        if (command.Transaction is null)
        {
            throw new InvalidOperationException(
                "Requête exécutée hors transaction : l'utilisateur courant n'est pas posé pour la RLS.");
        }
    }
}
