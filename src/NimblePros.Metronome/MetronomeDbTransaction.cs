using System.Data;
using System.Data.Common;

namespace NimblePros.Metronome;

/// <summary>
/// A transaction started on a <see cref="MetronomeDbConnection"/>. Its <see cref="Connection"/> is the
/// wrapping connection, so it can be passed to commands and to Dapper calls made on that connection.
/// </summary>
public class MetronomeDbTransaction : DbTransaction
{
  private readonly MetronomeDbConnection _connection;
  private bool _innerDisposed;

  internal MetronomeDbTransaction(DbTransaction innerTransaction, MetronomeDbConnection connection)
  {
    InnerTransaction = innerTransaction;
    _connection = connection;
  }

  /// <summary>The wrapped provider transaction.</summary>
  public DbTransaction InnerTransaction { get; }

  protected override DbConnection DbConnection => _connection;

  public override IsolationLevel IsolationLevel => InnerTransaction.IsolationLevel;

  public override bool SupportsSavepoints => InnerTransaction.SupportsSavepoints;

  public override void Commit() => InnerTransaction.Commit();

  public override Task CommitAsync(CancellationToken cancellationToken = default) => InnerTransaction.CommitAsync(cancellationToken);

  public override void Rollback() => InnerTransaction.Rollback();

  public override Task RollbackAsync(CancellationToken cancellationToken = default) => InnerTransaction.RollbackAsync(cancellationToken);

  public override void Save(string savepointName) => InnerTransaction.Save(savepointName);

  public override Task SaveAsync(string savepointName, CancellationToken cancellationToken = default) =>
    InnerTransaction.SaveAsync(savepointName, cancellationToken);

  public override void Rollback(string savepointName) => InnerTransaction.Rollback(savepointName);

  public override Task RollbackAsync(string savepointName, CancellationToken cancellationToken = default) =>
    InnerTransaction.RollbackAsync(savepointName, cancellationToken);

  public override void Release(string savepointName) => InnerTransaction.Release(savepointName);

  public override Task ReleaseAsync(string savepointName, CancellationToken cancellationToken = default) =>
    InnerTransaction.ReleaseAsync(savepointName, cancellationToken);

  protected override void Dispose(bool disposing)
  {
    if (disposing && !_innerDisposed)
    {
      _innerDisposed = true;
      InnerTransaction.Dispose();
    }
    base.Dispose(disposing);
  }

  public override async ValueTask DisposeAsync()
  {
    // An uncommitted transaction is rolled back here, so the provider's async rollback is used.
    if (!_innerDisposed)
    {
      _innerDisposed = true;
      await InnerTransaction.DisposeAsync().ConfigureAwait(false);
    }
    Dispose();
  }
}
