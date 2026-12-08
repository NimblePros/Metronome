using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace NimblePros.Metronome;

/// <summary>
/// A command created by <see cref="MetronomeDbConnection"/>. Each successful execution is recorded on the
/// current request's <see cref="DbCallCounter"/>.
/// </summary>
public class MetronomeDbCommand : DbCommand
{
  // Provider-specific settings that Dapper sets when it finds them on the command's type, such as Oracle's
  // BindByName. They're forwarded to the inner command when its type has them.
  private static readonly ConcurrentDictionary<(Type, string), PropertyInfo?> ProviderProperties = new();

  private MetronomeDbConnection? _connection;
  private MetronomeDbTransaction? _transaction;
  private bool _innerDisposed;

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
    // The provider may clear its transaction once it completes; only report the wrapper while it's still set.
    get => _transaction is not null && ReferenceEquals(InnerCommand.Transaction, _transaction.InnerTransaction)
      ? _transaction
      : InnerCommand.Transaction;
    set
    {
      _transaction = value as MetronomeDbTransaction;
      InnerCommand.Transaction = _transaction?.InnerTransaction ?? value;
    }
  }

  /// <summary>Forwarded to the inner command if it has this property (for example, Oracle); otherwise ignored.</summary>
  public bool BindByName
  {
    get => GetProviderProperty<bool>(nameof(BindByName));
    set => SetProviderProperty(nameof(BindByName), value);
  }

  /// <summary>Forwarded to the inner command if it has this property (for example, Oracle); otherwise ignored.</summary>
  public int InitialLONGFetchSize
  {
    get => GetProviderProperty<int>(nameof(InitialLONGFetchSize));
    set => SetProviderProperty(nameof(InitialLONGFetchSize), value);
  }

  /// <summary>Forwarded to the inner command if it has this property (for example, Oracle); otherwise ignored.</summary>
  public long FetchSize
  {
    get => GetProviderProperty<long>(nameof(FetchSize));
    set => SetProviderProperty(nameof(FetchSize), value);
  }

  private PropertyInfo? FindProviderProperty(string name, Type type) =>
    ProviderProperties.GetOrAdd((InnerCommand.GetType(), name), static key =>
    {
      var property = key.Item1.GetProperty(key.Item2, BindingFlags.Public | BindingFlags.Instance);
      return property is { CanRead: true, CanWrite: true } ? property : null;
    }) is { } found && found.PropertyType == type ? found : null;

  private T GetProviderProperty<T>(string name) where T : struct =>
    FindProviderProperty(name, typeof(T))?.GetValue(InnerCommand) is T value ? value : default;

  private void SetProviderProperty<T>(string name, T value) where T : struct =>
    FindProviderProperty(name, typeof(T))?.SetValue(InnerCommand, value);

  protected override DbParameterCollection DbParameterCollection => InnerCommand.Parameters;

  protected override DbParameter CreateDbParameter() => InnerCommand.CreateParameter();

  public override void Cancel() => InnerCommand.Cancel();

  public override void Prepare() => InnerCommand.Prepare();

  public override Task PrepareAsync(CancellationToken cancellationToken = default) => InnerCommand.PrepareAsync(cancellationToken);

  public override int ExecuteNonQuery()
  {
    var start = Stopwatch.GetTimestamp();
    var result = InnerCommand.ExecuteNonQuery();
    RecordCall(start);
    return result;
  }

  public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
  {
    var start = Stopwatch.GetTimestamp();
    var result = await InnerCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    RecordCall(start);
    return result;
  }

  public override object? ExecuteScalar()
  {
    var start = Stopwatch.GetTimestamp();
    var result = InnerCommand.ExecuteScalar();
    RecordCall(start);
    return result;
  }

  public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
  {
    var start = Stopwatch.GetTimestamp();
    var result = await InnerCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    RecordCall(start);
    return result;
  }

  protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
  {
    var start = Stopwatch.GetTimestamp();
    var result = InnerCommand.ExecuteReader(behavior);
    RecordCall(start);
    return result;
  }

  protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
  {
    var start = Stopwatch.GetTimestamp();
    var result = await InnerCommand.ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false);
    RecordCall(start);
    return result;
  }

  private void RecordCall(long startTimestamp) => _connection?.RecordCall(Stopwatch.GetElapsedTime(startTimestamp));

  protected override void Dispose(bool disposing)
  {
    if (disposing && !_innerDisposed)
    {
      _innerDisposed = true;
      InnerCommand.Dispose();
    }
    base.Dispose(disposing);
  }

  public override async ValueTask DisposeAsync()
  {
    if (!_innerDisposed)
    {
      _innerDisposed = true;
      await InnerCommand.DisposeAsync().ConfigureAwait(false);
    }
    // Raises Disposed; the inner command is already disposed.
    Dispose();
  }
}
