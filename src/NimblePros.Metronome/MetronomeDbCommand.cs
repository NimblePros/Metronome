using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace NimblePros.Metronome;

/// <summary>
/// A command created by <see cref="MetronomeDbConnection"/>. Each successful execution is recorded on the
/// current request's <see cref="DbCallCounter"/>.
/// </summary>
public class MetronomeDbCommand : DbCommand
{
  private MetronomeDbConnection? _connection;
  private MetronomeDbTransaction? _transaction;

  internal MetronomeDbCommand(DbCommand innerCommand, MetronomeDbConnection connection)
  {
    InnerCommand = innerCommand;
    _connection = connection;
  }

  /// <summary>The wrapped provider command.</summary>
  public DbCommand InnerCommand { get; }

  [AllowNull]
  public override string CommandText
  {
    get => InnerCommand.CommandText;
    set => InnerCommand.CommandText = value;
  }

  public override int CommandTimeout
  {
    get => InnerCommand.CommandTimeout;
    set => InnerCommand.CommandTimeout = value;
  }

  public override CommandType CommandType
  {
    get => InnerCommand.CommandType;
    set => InnerCommand.CommandType = value;
  }

  public override bool DesignTimeVisible
  {
    get => InnerCommand.DesignTimeVisible;
    set => InnerCommand.DesignTimeVisible = value;
  }

  public override UpdateRowSource UpdatedRowSource
  {
    get => InnerCommand.UpdatedRowSource;
    set => InnerCommand.UpdatedRowSource = value;
  }

  protected override DbConnection? DbConnection
  {
    get => _connection ?? InnerCommand.Connection;
    set
    {
      // Commands run on a connection that isn't wrapped are still sent, just not counted.
      _connection = value as MetronomeDbConnection;
      InnerCommand.Connection = _connection?.InnerConnection ?? value;
    }
  }

  protected override DbTransaction? DbTransaction
  {
    get => _transaction ?? InnerCommand.Transaction;
    set
    {
      _transaction = value as MetronomeDbTransaction;
      InnerCommand.Transaction = _transaction?.InnerTransaction ?? value;
    }
  }

  protected override DbParameterCollection DbParameterCollection => InnerCommand.Parameters;

  protected override DbParameter CreateDbParameter() => InnerCommand.CreateParameter();

  public override void Cancel() => InnerCommand.Cancel();

  public override void Prepare() => InnerCommand.Prepare();

  public override Task PrepareAsync(CancellationToken cancellationToken = default) => InnerCommand.PrepareAsync(cancellationToken);

  public override int ExecuteNonQuery()
  {
    var stopwatch = Stopwatch.StartNew();
    var result = InnerCommand.ExecuteNonQuery();
    RecordCall(stopwatch);
    return result;
  }

  public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
  {
    var stopwatch = Stopwatch.StartNew();
    var result = await InnerCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    RecordCall(stopwatch);
    return result;
  }

  public override object? ExecuteScalar()
  {
    var stopwatch = Stopwatch.StartNew();
    var result = InnerCommand.ExecuteScalar();
    RecordCall(stopwatch);
    return result;
  }

  public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
  {
    var stopwatch = Stopwatch.StartNew();
    var result = await InnerCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    RecordCall(stopwatch);
    return result;
  }

  protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
  {
    var stopwatch = Stopwatch.StartNew();
    var result = InnerCommand.ExecuteReader(behavior);
    RecordCall(stopwatch);
    return result;
  }

  protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
  {
    var stopwatch = Stopwatch.StartNew();
    var result = await InnerCommand.ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false);
    RecordCall(stopwatch);
    return result;
  }

  private void RecordCall(Stopwatch stopwatch) => _connection?.RecordCall(stopwatch.Elapsed);

  protected override void Dispose(bool disposing)
  {
    if (disposing)
    {
      InnerCommand.Dispose();
    }
    base.Dispose(disposing);
  }
}
