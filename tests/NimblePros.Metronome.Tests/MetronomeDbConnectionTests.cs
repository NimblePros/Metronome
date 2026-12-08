using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace NimblePros.Metronome.Tests;

public sealed class MetronomeDbConnectionTests : IDisposable
{
  private readonly ServiceProvider _services;
  private readonly IServiceScope _requestScope;
  private readonly HttpContextAccessor _accessor = new();
  private readonly MetronomeDbConnection _connection;

  public MetronomeDbConnectionTests()
  {
    _services = new ServiceCollection().AddScoped<DbCallCounter>().BuildServiceProvider();
    _requestScope = _services.CreateScope();
    _accessor.HttpContext = new DefaultHttpContext { RequestServices = _requestScope.ServiceProvider };

    _connection = new SqliteConnection("Data Source=:memory:").WithMetronome(_accessor);
    _connection.Open();
    using var command = _connection.InnerConnection.CreateCommand();
    command.CommandText = """
      CREATE TABLE Customers (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL);
      CREATE TABLE Orders (Id INTEGER PRIMARY KEY, CustomerId INTEGER NOT NULL, Total INTEGER NOT NULL);
      INSERT INTO Customers (Id, Name) VALUES (1, 'Ada'), (2, 'Grace');
      INSERT INTO Orders (Id, CustomerId, Total) VALUES (10, 1, 5), (11, 2, 7);
      """;
    command.ExecuteNonQuery();
  }

  public void Dispose()
  {
    _accessor.HttpContext = null;
    _connection.Dispose();
    _requestScope.Dispose();
    _services.Dispose();
  }

  private DbCallCounter Counter => _requestScope.ServiceProvider.GetRequiredService<DbCallCounter>();

  public sealed record Customer(long Id, string Name);

  public sealed class Order
  {
    public long Id { get; set; }
    public long Total { get; set; }
    public Customer? Customer { get; set; }
  }

  [Fact]
  public void AdoNetCalls_AreRecorded()
  {
    using var command = _connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM Customers";
    Assert.Equal(2L, command.ExecuteScalar());

    command.CommandText = "UPDATE Customers SET Name = Name";
    Assert.Equal(2, command.ExecuteNonQuery());

    command.CommandText = "SELECT Name FROM Customers ORDER BY Id";
    using (var reader = command.ExecuteReader())
    {
      Assert.True(reader.Read());
      Assert.Equal("Ada", reader.GetString(0));
    }

    Assert.Equal(3, Counter.CallCount);
    Assert.True(Counter.TotalTimeSpan > TimeSpan.Zero);
  }

  [Fact]
  public async Task AsyncAdoNetCalls_AreRecorded()
  {
    await using var command = _connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM Customers";
    Assert.Equal(2L, await command.ExecuteScalarAsync());

    command.CommandText = "UPDATE Customers SET Name = Name";
    Assert.Equal(2, await command.ExecuteNonQueryAsync());

    command.CommandText = "SELECT Name FROM Customers ORDER BY Id";
    await using (var reader = await command.ExecuteReaderAsync())
    {
      Assert.True(await reader.ReadAsync());
    }

    Assert.Equal(3, Counter.CallCount);
  }

  [Fact]
  public void Parameters_ArePassedToTheProvider()
  {
    using var command = _connection.CreateCommand();
    command.CommandText = "SELECT Name FROM Customers WHERE Id = @id";
    var parameter = command.CreateParameter();
    parameter.ParameterName = "@id";
    parameter.Value = 2;
    command.Parameters.Add(parameter);

    Assert.Equal("Grace", command.ExecuteScalar());
    Assert.Equal(1, Counter.CallCount);
  }

  [Fact]
  public async Task DapperCalls_AreRecordedWithoutPassingTheCounter()
  {
    var names = await _connection.QueryAsync<string>("SELECT Name FROM Customers WHERE Id > @min", new { min = 0 });
    var count = _connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Orders");
    var updated = await _connection.ExecuteAsync("UPDATE Orders SET Total = Total + 1");

    Assert.Equal(["Ada", "Grace"], names.Order());
    Assert.Equal(2, count);
    Assert.Equal(2, updated);
    Assert.Equal(3, Counter.CallCount);
  }

  [Fact]
  public async Task DapperMultiMappingQuery_IsRecorded()
  {
    var orders = await _connection.QueryAsync<Order, Customer, Order>(
      "SELECT o.Id, o.Total, c.Id, c.Name FROM Orders o JOIN Customers c ON c.Id = o.CustomerId ORDER BY o.Id",
      (order, customer) =>
      {
        order.Customer = customer;
        return order;
      });

    Assert.Equal(["Ada", "Grace"], orders.Select(o => o.Customer!.Name));
    Assert.Equal(1, Counter.CallCount);
  }

  [Fact]
  public async Task DapperQueryMultiple_IsRecordedAsOneCall()
  {
    await using (var grid = await _connection.QueryMultipleAsync("SELECT COUNT(*) FROM Customers; SELECT COUNT(*) FROM Orders"))
    {
      Assert.Equal(2, await grid.ReadSingleAsync<int>());
      Assert.Equal(2, await grid.ReadSingleAsync<int>());
    }

    Assert.Equal(1, Counter.CallCount);
  }

  [Fact]
  public async Task Transactions_WorkThroughTheWrapper()
  {
    await using (var transaction = await _connection.BeginTransactionAsync())
    {
      Assert.Same(_connection, transaction.Connection);
      await _connection.ExecuteAsync("DELETE FROM Orders", transaction: transaction);
      await transaction.RollbackAsync();
    }

    using (var transaction = _connection.BeginTransaction(IsolationLevel.Serializable))
    {
      Assert.Equal(IsolationLevel.Serializable, transaction.IsolationLevel);
      _connection.Execute("INSERT INTO Customers (Id, Name) VALUES (3, 'Linus')", transaction: transaction);
      transaction.Commit();
    }

    Assert.Equal(3, _connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Customers"));
    Assert.Equal(2, _connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Orders"));
    Assert.Equal(4, Counter.CallCount);
  }

  [Fact]
  public void CommandTransaction_IsUnwrappedForTheProvider()
  {
    using var transaction = _connection.BeginTransaction();
    using var command = _connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = "DELETE FROM Orders";

    Assert.Same(transaction, command.Transaction);
    Assert.Same(((MetronomeDbTransaction)transaction).InnerTransaction, ((MetronomeDbCommand)command).InnerCommand.Transaction);
    Assert.Equal(2, command.ExecuteNonQuery());
    transaction.Rollback();
  }

  [Fact]
  public async Task FailedCalls_AreNotRecorded()
  {
    Assert.Throws<SqliteException>(() => _connection.Execute("SELECT * FROM Missing"));
    await Assert.ThrowsAsync<SqliteException>(() => _connection.QueryAsync<int>("SELECT * FROM Missing"));

    Assert.Equal(0, Counter.CallCount);
  }

  [Fact]
  public void CallsOutsideARequest_RunWithoutBeingRecorded()
  {
    _accessor.HttpContext = null;

    Assert.Equal(2, _connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Customers"));
    Assert.Equal(0, Counter.CallCount);
  }

  [Fact]
  public void CallsAfterTheRequestScopeIsDisposed_RunWithoutError()
  {
    _requestScope.Dispose();

    Assert.Equal(2, _connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Customers"));
  }

  [Fact]
  public void DefaultAccessor_SeesTheCurrentRequest()
  {
    // Any HttpContextAccessor sees the HttpContext set on another, as the one registered by AddMetronome is.
    using var connection = new SqliteConnection("Data Source=:memory:").WithMetronome();

    connection.ExecuteScalar<int>("SELECT 1");

    Assert.Equal(1, Counter.CallCount);
  }

  [Fact]
  public void WithMetronome_DoesNotWrapTwice()
  {
    Assert.Same(_connection, _connection.WithMetronome());
  }

  [Fact]
  public async Task ConnectionMembers_AreForwarded()
  {
    using var connection = new SqliteConnection("Data Source=:memory:").WithMetronome(_accessor);
    var states = new List<ConnectionState>();
    connection.StateChange += (_, e) => states.Add(e.CurrentState);

    Assert.Equal("Data Source=:memory:", connection.ConnectionString);
    Assert.Equal(ConnectionState.Closed, connection.State);

    await connection.OpenAsync();
    Assert.Equal(ConnectionState.Open, connection.State);
    Assert.Equal("main", connection.Database);
    Assert.False(string.IsNullOrEmpty(connection.ServerVersion));

    await connection.CloseAsync();
    Assert.Equal(ConnectionState.Closed, connection.InnerConnection.State);
    Assert.Equal([ConnectionState.Open, ConnectionState.Closed], states);
  }

  [Fact]
  public async Task Dispose_DisposesTheInnerConnection()
  {
    var inner = new SqliteConnection("Data Source=:memory:");
    var disposed = false;
    inner.Disposed += (_, _) => disposed = true;
    await using (var connection = inner.WithMetronome(_accessor))
    {
      await connection.OpenAsync();
    }

    Assert.True(disposed);
    Assert.Equal(ConnectionState.Closed, inner.State);
  }

  [Fact]
  public void StateChange_IsRaisedByTheWrapper_IncludingOnDispose()
  {
    var connection = new SqliteConnection("Data Source=:memory:").WithMetronome(_accessor);
    var events = new List<(object Sender, ConnectionState State)>();
    connection.StateChange += (sender, e) => events.Add((sender, e.CurrentState));

    connection.Open();
    connection.Dispose();

    Assert.Equal([(connection, ConnectionState.Open), (connection, ConnectionState.Closed)], events);
  }

  [Fact]
  public async Task AsyncDisposeOfAnUncommittedTransaction_RollsBack()
  {
    await using (var transaction = await _connection.BeginTransactionAsync())
    {
      await _connection.ExecuteAsync("DELETE FROM Orders", transaction: transaction);
    }

    Assert.Equal(2, _connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Orders"));
  }

  [Fact]
  public async Task CommandDisposeAsync_DisposesTheInnerCommand()
  {
    var command = (MetronomeDbCommand)_connection.CreateCommand();
    var disposed = 0;
    command.InnerCommand.Disposed += (_, _) => disposed++;

    await command.DisposeAsync();
    command.Dispose();

    Assert.Equal(1, disposed);
  }

  [Fact]
  public void CommandTransaction_IsClearedWhenTheProviderClearsIt()
  {
    using var transaction = _connection.BeginTransaction();
    using var command = _connection.CreateCommand();
    command.Transaction = transaction;

    ((MetronomeDbCommand)command).InnerCommand.Transaction = null;

    Assert.Null(command.Transaction);
  }

  [Fact]
  public void CommandConnection_CanBeSetToAnUnwrappedConnection()
  {
    using var other = new SqliteConnection("Data Source=:memory:");
    other.Open();
    using var command = _connection.CreateCommand();
    command.Connection = other;
    command.CommandText = "SELECT 1";

    Assert.Same(other, command.Connection);
    Assert.Equal(1L, command.ExecuteScalar());
    Assert.Equal(0, Counter.CallCount);
  }

  [Fact]
  public void ProviderFactory_IsTheInnerConnections()
  {
    Assert.Same(SqliteFactory.Instance, DbProviderFactories.GetFactory(_connection));
  }

  private sealed class OracleLikeCommand : DbCommand
  {
    public bool BindByName { get; set; }
    public long FetchSize { get; set; }
    public int InitialLONGFetchSize { get; set; }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string CommandText { get; set; } = "";
    public override int CommandTimeout { get; set; }
    public override CommandType CommandType { get; set; }
    public override bool DesignTimeVisible { get; set; }
    public override UpdateRowSource UpdatedRowSource { get; set; }
    protected override DbConnection? DbConnection { get; set; }
    protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();
    protected override DbTransaction? DbTransaction { get; set; }
    public override void Cancel() { }
    public override int ExecuteNonQuery() => 0;
    public override object? ExecuteScalar() => null;
    public override void Prepare() { }
    protected override DbParameter CreateDbParameter() => throw new NotSupportedException();
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
  }

  [Fact]
  public void ProviderCommandSettings_AreForwardedWhenTheProviderHasThem()
  {
    var inner = new OracleLikeCommand();
    using var command = new MetronomeDbCommand(inner, _connection)
    {
      BindByName = true,
      FetchSize = 1024,
      InitialLONGFetchSize = -1,
    };

    Assert.True(inner.BindByName);
    Assert.Equal(1024, inner.FetchSize);
    Assert.Equal(-1, inner.InitialLONGFetchSize);
    Assert.True(command.BindByName);
  }

  [Fact]
  public void ProviderCommandSettings_AreIgnoredWhenTheProviderLacksThem()
  {
    using var command = (MetronomeDbCommand)_connection.CreateCommand();

    command.BindByName = true;

    Assert.False(command.BindByName);
  }

  [Fact]
  public async Task ConcurrentCalls_AreAllRecorded()
  {
    const int callsPerTask = 200;
    const int taskCount = 8;

    await Task.WhenAll(Enumerable.Range(0, taskCount).Select(_ => Task.Run(() =>
    {
      using DbConnection connection = new SqliteConnection("Data Source=:memory:").WithMetronome(_accessor);
      for (var i = 0; i < callsPerTask; i++)
      {
        connection.ExecuteScalar<int>("SELECT 1");
      }
    })));

    Assert.Equal(callsPerTask * taskCount, Counter.CallCount);
  }
}
