using System.Data;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Item = NimblePros.Metronome.Tests.MetronomeIntegrationTests.Item;
using TestDbContext = NimblePros.Metronome.Tests.MetronomeIntegrationTests.TestDbContext;

namespace NimblePros.Metronome.Tests;

/// <summary>
/// Checks that EF Core and Dapper used together, including on the same connection, count each call once.
/// </summary>
public sealed class EfCoreAndDapperTests : IDisposable
{
  private readonly ServiceProvider _services;
  private readonly IServiceScope _requestScope;
  private readonly HttpContextAccessor _accessor = new();
  private readonly SqliteConnection _sqlite = new("Data Source=:memory:");

  public EfCoreAndDapperTests()
  {
    _services = new ServiceCollection().AddScoped<DbCallCounter>().BuildServiceProvider();
    _requestScope = _services.CreateScope();
    _accessor.HttpContext = new DefaultHttpContext { RequestServices = _requestScope.ServiceProvider };
    _sqlite.Open();
  }

  public void Dispose()
  {
    _accessor.HttpContext = null;
    _sqlite.Dispose();
    _requestScope.Dispose();
    _services.Dispose();
  }

  private DbCallCounter Counter => _requestScope.ServiceProvider.GetRequiredService<DbCallCounter>();

  private TestDbContext CreateContext(System.Data.Common.DbConnection connection)
  {
    var options = new DbContextOptionsBuilder<TestDbContext>()
      .UseSqlite(connection)
      .AddInterceptors(new DbCallCountingInterceptor(_accessor))
      .Options;
    var db = new TestDbContext(options);
    db.Database.EnsureCreated();
    return db;
  }

  [Fact]
  public async Task EfCoreOnAWrappedConnection_CountsEachCallOnce()
  {
    await using var db = CreateContext(_sqlite.WithMetronome(_accessor));
    var before = Counter.CallCount; // EnsureCreated

    db.Items.Add(new Item { Name = "one" });
    await db.SaveChangesAsync();
    Assert.Equal(1, await db.Items.CountAsync());

    Assert.Equal(before + 2, Counter.CallCount);
  }

  [Fact]
  public async Task DapperOnTheContextsConnection_IsCountedOnce_AndLeavesTheContextUsable()
  {
    await using var db = CreateContext(_sqlite);
    var before = Counter.CallCount; // EnsureCreated

    await using (var connection = db.Database.GetDbConnection().WithMetronome(_accessor, ownsConnection: false))
    {
      await connection.ExecuteAsync("INSERT INTO Items (Name) VALUES ('one')");
    }

    // The context's connection wasn't disposed with the wrapper.
    Assert.Equal(ConnectionState.Open, _sqlite.State);
    Assert.Equal(1, await db.Items.CountAsync());
    Assert.Equal(before + 2, Counter.CallCount);
  }

  [Fact]
  public async Task DapperCanJoinTheContextsTransaction()
  {
    await using var db = CreateContext(_sqlite);
    var connection = db.Database.GetDbConnection().WithMetronome(_accessor, ownsConnection: false);

    await using (var transaction = await db.Database.BeginTransactionAsync())
    {
      db.Items.Add(new Item { Name = "from EF" });
      await db.SaveChangesAsync();
      await connection.ExecuteAsync("INSERT INTO Items (Name) VALUES ('from Dapper')",
        transaction: transaction.GetDbTransaction());
      await transaction.RollbackAsync();
    }

    Assert.Equal(0, await db.Items.CountAsync());
  }

  [Fact]
  public async Task CounterOverloadOnAWrappedConnection_IsCountedOnce()
  {
    using var connection = new SqliteConnection("Data Source=:memory:").WithMetronome(_accessor);

    await connection.ExecuteScalarAsync<int>(Counter, "SELECT 1");
    connection.Execute(Counter, "SELECT 1");

    Assert.Equal(2, Counter.CallCount);
  }
}
