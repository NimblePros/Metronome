using System.Data.Common;
using System.Net;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace NimblePros.Metronome.Tests;

/// <summary>
/// Checks that Dapper calls made through a connection wrapped once at registration are counted per request,
/// with no counter passed at the call sites.
/// </summary>
public sealed class MetronomeDbConnectionIntegrationTests : IAsyncDisposable
{
  private readonly string _connectionString = $"Data Source=metronome-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
  private readonly SqliteConnection _keepAlive;
  private WebApplication? _app;

  public MetronomeDbConnectionIntegrationTests()
  {
    _keepAlive = new SqliteConnection(_connectionString);
    _keepAlive.Open();
    _keepAlive.Execute("CREATE TABLE Items (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL)");
  }

  public async ValueTask DisposeAsync()
  {
    if (_app is not null)
    {
      await _app.DisposeAsync();
    }
    await _keepAlive.DisposeAsync();
  }

  private async Task<HttpClient> StartAppAsync()
  {
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseTestServer();
    builder.Host.UseDefaultServiceProvider(o =>
    {
      o.ValidateScopes = true;
      o.ValidateOnBuild = true;
    });
    builder.Logging.ClearProviders();

    builder.Services.AddMetronome();
    builder.Services.AddScoped<DbConnection>(_ => new SqliteConnection(_connectionString).WithMetronome());

    _app = builder.Build();
    _app.UseMetronomeLoggingMiddleware();

    // Makes inserts + 1 database calls: one INSERT per item, then one COUNT.
    _app.MapGet("/dapper/{inserts:int}", async (int inserts, DbConnection connection) =>
    {
      for (var i = 0; i < inserts; i++)
      {
        await connection.ExecuteAsync("INSERT INTO Items (Name) VALUES (@name)", new { name = $"item {i}" });
      }
      return await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Items");
    });

    // Makes the given number of read-only calls, so concurrent requests don't contend for write locks.
    _app.MapGet("/select/{calls:int}", async (int calls, DbConnection connection) =>
    {
      for (var i = 0; i < calls; i++)
      {
        await connection.QueryAsync<int>("SELECT Id FROM Items");
      }
      return calls;
    });

    await _app.StartAsync();
    return _app.GetTestClient();
  }

  private static Task<int> GetDbCallCountAsync(HttpClient client, int inserts) =>
    GetDbCallCountAsync(client, $"/dapper/{inserts}");

  private static async Task<int> GetDbCallCountAsync(HttpClient client, string path)
  {
    var response = await client.GetAsync(path);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    var header = Assert.Single(response.Headers.GetValues(CombinedCallLoggingMiddleware.HeaderName));
    var dbCallCount = header.Split(';').Select(p => p.Split('=')).Single(p => p[0] == "DbCallCount")[1];
    return int.Parse(dbCallCount);
  }

  [Fact]
  public async Task EachRequest_CountsOnlyItsOwnCalls()
  {
    var client = await StartAppAsync();

    Assert.Equal(3, await GetDbCallCountAsync(client, inserts: 2));
    Assert.Equal(1, await GetDbCallCountAsync(client, inserts: 0));
    Assert.Equal(4, await GetDbCallCountAsync(client, inserts: 3));
  }

  [Fact]
  public async Task ConcurrentRequests_EachCountOnlyTheirOwnCalls()
  {
    var client = await StartAppAsync();

    var counts = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => GetDbCallCountAsync(client, $"/select/{i % 4}")));

    Assert.Equal(Enumerable.Range(0, 20).Select(i => i % 4), counts);
  }

  [Fact]
  public async Task CallsOutsideARequest_AreNotCountedAndDoNotFail()
  {
    await StartAppAsync();

    await using var scope = _app!.Services.CreateAsyncScope();
    var connection = scope.ServiceProvider.GetRequiredService<DbConnection>();
    Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Items"));
    Assert.Null(scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext);
  }
}
