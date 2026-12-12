using Microsoft.EntityFrameworkCore.Storage;
using System;
using System.Data;

namespace Breeze.Persistence.EFCore {
  /// <summary>
  /// Presents an EF Core transaction as an <see cref="IDbTransaction"/>, which is what the save
  /// pipeline in <see cref="PersistenceManager"/> works with.
  /// </summary>
  /// <remarks>
  /// The save must end EF Core's transaction, not the DbTransaction underneath it
  /// (<see cref="DbContextTransactionExtensions.GetDbTransaction"/>). EF Core isn't told when that
  /// one is committed: it would keep the finished transaction as the context's current one, refuse
  /// to start another, and leave the connection open.
  /// </remarks>
  internal sealed class EFTransactionWrapper : IDbTransaction {
    private readonly IDbContextTransaction _transaction;
    private readonly IDbTransaction _dbTransaction;
    private readonly Action _onDispose;

    /// <param name="transaction">The transaction EF Core started.</param>
    /// <param name="onDispose">Called once the transaction is over and disposed.</param>
    internal EFTransactionWrapper(IDbContextTransaction transaction, Action onDispose) {
      _transaction = transaction;
      _dbTransaction = transaction.GetDbTransaction();
      _onDispose = onDispose;
    }

    /// <summary> The connection this transaction runs on; null once it is over. </summary>
    public IDbConnection? Connection => _dbTransaction.Connection;

    /// <summary> The isolation level the transaction was begun with. </summary>
    public IsolationLevel IsolationLevel => _dbTransaction.IsolationLevel;

    /// <summary> Commit the EF Core transaction. </summary>
    public void Commit() => _transaction.Commit();

    /// <summary> Roll back the EF Core transaction. </summary>
    public void Rollback() => _transaction.Rollback();

    /// <summary> Dispose the EF Core transaction, which also lets go of the connection it held open. </summary>
    public void Dispose() {
      _transaction.Dispose();
      _onDispose();
    }
  }
}
