using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;

namespace NimblePros.Metronome;

/// <summary>
/// A <see cref="DbConnection"/> that wraps another connection and records every command it runs on the
/// current request's <see cref="DbCallCounter"/>, so Dapper and plain ADO.NET calls made through it are
/// counted with no change to call sites. Create one with <see cref="DbConnectionExtensions.WithMetronome(DbConnection, bool)"/>.
/// As with EF Core tracking, only commands that succeed are counted, commands run outside a request are not
/// counted, and a reader is timed until it is returned, not until its rows are read.
/// <para>
/// Code that checks the connection's type sees this wrapper instead of the provider's connection. For example,
/// Dapper only passes arrays as native parameters for connections named like <c>NpgsqlConnection</c>, so on a
/// wrapped Npgsql connection it expands them into a list (<c>ANY(@ids)</c> then fails). Batches aren't supported.
/// </para>
/// </summary>
public class MetronomeDbConnection : DbConnection
{
  // HttpContextAccessor keeps the current HttpContext in a static AsyncLocal, so this instance sees the
  // request set on the one registered by AddMetronome.
  private static readonly IHttpContextAccessor SharedAccessor = new HttpContextAccessor();

  private readonly IHttpContextAccessor _accessor;
  private readonly bool _ownsConnection;

  /// <param name="innerConnection">The connection to wrap.</param>
  /// <param name="ownsConnection">
  /// Whether disposing this wrapper disposes <paramref name="innerConnection"/>. Pass <see langword="false"/> when
  /// something else manages the connection, such as the connection of an EF Core <c>DbContext</c>.
  /// </param>
  public MetronomeDbConnection(DbConnection innerConnection, bool ownsConnection = true)
    : this(innerConnection, SharedAccessor, ownsConnection)
  {
  }

  /// <param name="innerConnection">The connection to wrap.</param>
  /// <param name="accessor">Finds the current request, whose <see cref="DbCallCounter"/> records the calls.</param>
  /// <param name="ownsConnection">
  /// Whether disposing this wrapper disposes <paramref name="innerConnection"/>. Pass <see langword="false"/> when
  /// something else manages the connection, such as the connection of an EF Core <c>DbContext</c>.
  /// </param>
  public MetronomeDbConnection(DbConnection innerConnection, IHttpContextAccessor accessor, bool ownsConnection = true)
  {
    ArgumentNullException.ThrowIfNull(innerConnection);
    ArgumentNullException.ThrowIfNull(accessor);
    InnerConnection = innerConnection;
    _accessor = accessor;
    _ownsConnection = ownsConnection;
    InnerConnection.StateChange += OnInnerStateChange;
  }

  /// <summary>
  /// The wrapped connection, for provider-specific features such as <c>SqlBulkCopy</c>. Commands run
  /// directly on it are not counted.
  /// </summary>
  public DbConnection InnerConnection { get; }

  private void OnInnerStateChange(object sender, StateChangeEventArgs e) => OnStateChange(e);

  internal void RecordCall(TimeSpan duration) => DbCallRecorder.RecordCall(_accessor, duration);

  [AllowNull]
  public override string ConnectionString
  {
    get => InnerConnection.ConnectionString;
    set => InnerConnection.ConnectionString = value;
  }

  public override int ConnectionTimeout => InnerConnection.ConnectionTimeout;
  public override string Database => InnerConnection.Database;
  public override string DataSource => InnerConnection.DataSource;
  public override string ServerVersion => InnerConnection.ServerVersion;
  public override ConnectionState State => InnerConnection.State;

  // Batches aren't wrapped, so they couldn't be counted; CreateBatch() throws NotSupportedException.
  public override bool CanCreateBatch => false;

  // Objects made by the provider's factory work on the inner connection and aren't counted.
  protected override DbProviderFactory? DbProviderFactory => DbProviderFactories.GetFactory(InnerConnection);

  public override void ChangeDatabase(string databaseName) => InnerConnection.ChangeDatabase(databaseName);

  public override Task ChangeDatabaseAsync(string databaseName, CancellationToken cancellationToken = default) =>
    InnerConnection.ChangeDatabaseAsync(databaseName, cancellationToken);

  public override void Open() => InnerConnection.Open();

  public override Task OpenAsync(CancellationToken cancellationToken) => InnerConnection.OpenAsync(cancellationToken);

  public override void Close() => InnerConnection.Close();

  public override Task CloseAsync() => InnerConnection.CloseAsync();

  public override void EnlistTransaction(System.Transactions.Transaction? transaction) =>
    InnerConnection.EnlistTransaction(transaction);

  public override DataTable GetSchema() => InnerConnection.GetSchema();

  public override DataTable GetSchema(string collectionName) => InnerConnection.GetSchema(collectionName);

  public override DataTable GetSchema(string collectionName, string?[] restrictionValues) =>
    InnerConnection.GetSchema(collectionName, restrictionValues);

  protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
    new MetronomeDbTransaction(InnerConnection.BeginTransaction(isolationLevel), this);

  protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken) =>
    new MetronomeDbTransaction(await InnerConnection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false), this);

  protected override DbCommand CreateDbCommand() => new MetronomeDbCommand(InnerConnection.CreateCommand(), this);

  private bool _innerDisposed;

  protected override void Dispose(bool disposing)
  {
    if (disposing && !_innerDisposed)
    {
      _innerDisposed = true;
      // Unsubscribed afterwards, so the Closed event raised by disposing an open connection is passed on.
      if (_ownsConnection)
      {
        InnerConnection.Dispose();
      }
      InnerConnection.StateChange -= OnInnerStateChange;
    }
    base.Dispose(disposing);
  }

  public override async ValueTask DisposeAsync()
  {
    if (!_innerDisposed)
    {
      _innerDisposed = true;
      if (_ownsConnection)
      {
        await InnerConnection.DisposeAsync().ConfigureAwait(false);
      }
      InnerConnection.StateChange -= OnInnerStateChange;
    }
    // Raises Disposed; the inner connection is already disposed.
    Dispose();
  }
}
