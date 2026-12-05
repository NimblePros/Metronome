using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;
using TestDbContext = NimblePros.Metronome.Tests.MetronomeIntegrationTests.TestDbContext;

namespace NimblePros.Metronome.Tests;

/// <summary>
/// Checks that database calls are counted per request with every way of registering a DbContext,
/// including pooled contexts and factories, whose options are built once and shared across requests.
/// Scope validation is on, so resolving a scoped service from the root provider fails the test.
/// </summary>
public sealed class DbContextRegistrationTests : IAsyncDisposable
{
  public enum Registration
  {
    AddDbContextWithProvider,
    AddDbContextWithoutProvider,
    AddDbContextPoolWithProvider,
    AddDbContextPoolWithoutProvider,
    AddDbContextFactoryWithProvider,
    AddDbContextFactoryWithoutProvider,
    AddPooledDbContextFactoryWithProvider,
    AddPooledDbContextFactoryWithoutProvider,
  }

  public static TheoryData<Registration> AllRegistrations => new(Enum.GetValues<Registration>());

  public static TheoryData<Registration> SharedOptionsRegistrations => new(
    Registration.AddDbContextPoolWithProvider,
    Registration.AddDbContextPoolWithoutProvider,
    Registration.AddDbContextFactoryWithProvider,
    Registration.AddDbContextFactoryWithoutProvider,
    Registration.AddPooledDbContextFactoryWithProvider,
    Registration.AddPooledDbContextFactoryWithoutProvider);

  // A shared-cache in-memory database, so each pooled or factory-created context can open its own
  // connection while the keep-alive connection holds the database open.
  private readonly string _connectionString = $"Data Source=metronome-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
  private readonly SqliteConnection _keepAlive;
  private WebApplication? _app;

  public DbContextRegistrationTests()
  {
    _keepAlive = new SqliteConnection(_connectionString);
  }

  public async ValueTask DisposeAsync()
  {
    if (_app is not null)
    {
      await _app.DisposeAsync();
    }
    await _keepAlive.DisposeAsync();
  }

  private void Register(IServiceCollection services, Registration registration)
  {
    switch (registration)
    {
      case Registration.AddDbContextWithProvider:
        services.AddDbContext<TestDbContext>((provider, options) =>
          options.UseSqlite(_connectionString).AddMetronomeDbTracking(provider));
        break;
      case Registration.AddDbContextWithoutProvider:
        services.AddDbContext<TestDbContext>(options =>
          options.UseSqlite(_connectionString).AddMetronomeDbTracking());
        break;
      case Registration.AddDbContextPoolWithProvider:
        services.AddDbContextPool<TestDbContext>((provider, options) =>
          options.UseSqlite(_connectionString).AddMetronomeDbTracking(provider));
        break;
      case Registration.AddDbContextPoolWithoutProvider:
        services.AddDbContextPool<TestDbContext>(options =>
          options.UseSqlite(_connectionString).AddMetronomeDbTracking());
        break;
      case Registration.AddDbContextFactoryWithProvider:
        services.AddDbContextFactory<TestDbContext>((provider, options) =>
          options.UseSqlite(_connectionString).AddMetronomeDbTracking(provider));
        break;
      case Registration.AddDbContextFactoryWithoutProvider:
        services.AddDbContextFactory<TestDbContext>(options =>
          options.UseSqlite(_connectionString).AddMetronomeDbTracking());
        break;
      case Registration.AddPooledDbContextFactoryWithProvider:
        services.AddPooledDbContextFactory<TestDbContext>((provider, options) =>
          options.UseSqlite(_connectionString).AddMetronomeDbTracking(provider));
        break;
      case Registration.AddPooledDbContextFactoryWithoutProvider:
        services.AddPooledDbContextFactory<TestDbContext>(options =>
          options.UseSqlite(_connectionString).AddMetronomeDbTracking());
        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(registration));
    }
  }

  private static bool UsesFactory(Registration registration) => registration is
    Registration.AddDbContextFactoryWithProvider or
    Registration.AddDbContextFactoryWithoutProvider or
    Registration.AddPooledDbContextFactoryWithProvider or
    Registration.AddPooledDbContextFactoryWithoutProvider;

  private async Task<HttpClient> StartAppAsync(Registration registration, Action<IServiceCollection>? configureServices = null)
  {
    await _keepAlive.OpenAsync();

    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseTestServer();
    builder.Host.UseDefaultServiceProvider(o =>
    {
      o.ValidateScopes = true;
      o.ValidateOnBuild = true;
    });
    builder.Logging.ClearProviders();

    configureServices?.Invoke(builder.Services);
    builder.Services.AddMetronome();
    Register(builder.Services, registration);

    _app = builder.Build();
    _app.UseMetronomeLoggingMiddleware();

    // Makes inserts + 1 database calls: one INSERT per item, then one COUNT.
    if (UsesFactory(registration))
    {
      _app.MapGet("/db/{inserts:int}", async (int inserts, IDbContextFactory<TestDbContext> factory) =>
      {
        await using var db = await factory.CreateDbContextAsync();
        return await InsertAndCountAsync(db, inserts);
      });
    }
    else
    {
      _app.MapGet("/db/{inserts:int}", (int inserts, TestDbContext db) => InsertAndCountAsync(db, inserts));
    }

    await _app.StartAsync();

    await using (var scope = _app.Services.CreateAsyncScope())
    {
      await UseContextAsync(scope, db => db.Database.EnsureCreatedAsync());
    }

    return _app.GetTestClient();
  }

  // Uses a context from a scope created outside a request, the way a hosted service or startup code would.
  private static async Task<T> UseContextAsync<T>(AsyncServiceScope scope, Func<TestDbContext, Task<T>> action)
  {
    var factory = scope.ServiceProvider.GetService<IDbContextFactory<TestDbContext>>();
    if (factory is not null)
    {
      await using var db = await factory.CreateDbContextAsync();
      return await action(db);
    }

    return await action(scope.ServiceProvider.GetRequiredService<TestDbContext>());
  }

  private static async Task<int> InsertAndCountAsync(TestDbContext db, int inserts)
  {
    for (var i = 0; i < inserts; i++)
    {
      db.Items.Add(new MetronomeIntegrationTests.Item { Name = $"item {i}" });
      await db.SaveChangesAsync();
    }
    return await db.Items.CountAsync();
  }

  private static async Task<int> GetDbCallCountAsync(HttpClient client, int inserts)
  {
    var response = await client.GetAsync($"/db/{inserts}");
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    var header = Assert.Single(response.Headers.GetValues(CombinedCallLoggingMiddleware.HeaderName));
    var dbCallCount = header.Split(';').Select(p => p.Split('=')).Single(p => p[0] == "DbCallCount")[1];
    return int.Parse(dbCallCount);
  }

  [Theory]
  [MemberData(nameof(AllRegistrations))]
  public async Task EachRequest_CountsOnlyItsOwnCalls(Registration registration)
  {
    var client = await StartAppAsync(registration);

    Assert.Equal(3, await GetDbCallCountAsync(client, inserts: 2));
    Assert.Equal(1, await GetDbCallCountAsync(client, inserts: 0));
    Assert.Equal(4, await GetDbCallCountAsync(client, inserts: 3));
  }

  [Theory]
  [MemberData(nameof(SharedOptionsRegistrations))]
  public async Task ConcurrentRequests_CountOnlyTheirOwnCalls(Registration registration)
  {
    var client = await StartAppAsync(registration);

    var inserts = Enumerable.Range(0, 20).Select(i => i % 4).ToArray();
    var counts = await Task.WhenAll(inserts.Select(n => GetDbCallCountAsync(client, n)));

    Assert.Equal(inserts.Select(n => n + 1), counts);
  }

  [Theory]
  [MemberData(nameof(AllRegistrations))]
  public async Task CallsOutsideARequest_RunWithoutBeingCounted(Registration registration)
  {
    var client = await StartAppAsync(registration);

    await using (var scope = _app!.Services.CreateAsyncScope())
    {
      Assert.Equal(1, await UseContextAsync(scope, db => InsertAndCountAsync(db, inserts: 1)));
      Assert.Equal(0, scope.ServiceProvider.GetRequiredService<DbCallCounter>().CallCount);
    }

    // A later request still starts from zero.
    Assert.Equal(1, await GetDbCallCountAsync(client, inserts: 0));
  }

  [Theory]
  [InlineData(Registration.AddDbContextWithoutProvider)]
  [InlineData(Registration.AddDbContextPoolWithoutProvider)]
  [InlineData(Registration.AddPooledDbContextFactoryWithoutProvider)]
  public async Task OverloadWithoutProvider_UsesTheAppsHttpContextAccessor(Registration registration)
  {
    // Registered before AddMetronome, so it replaces the default accessor.
    var client = await StartAppAsync(registration,
      services => services.AddSingleton<IHttpContextAccessor, InstanceHttpContextAccessor>());

    Assert.Equal(3, await GetDbCallCountAsync(client, inserts: 2));
    Assert.Equal(1, await GetDbCallCountAsync(client, inserts: 0));
  }

  [Fact]
  public void Interceptor_SkipsCounting_WhenTheRequestsServicesAreDisposed()
  {
    var services = new ServiceCollection().AddScoped<DbCallCounter>().BuildServiceProvider();
    var scope = services.CreateScope();
    var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
    scope.Dispose();
    var interceptor = new DbCallCountingInterceptor(new InstanceHttpContextAccessor { HttpContext = context });

    var exception = Record.Exception(() => interceptor.RecordCall(TimeSpan.FromMilliseconds(1)));

    Assert.Null(exception);
  }

  // An accessor that keeps the HttpContext in its own field instead of HttpContextAccessor's static storage.
  private sealed class InstanceHttpContextAccessor : IHttpContextAccessor
  {
    private readonly AsyncLocal<HttpContext?> _current = new();

    public HttpContext? HttpContext
    {
      get => _current.Value;
      set => _current.Value = value;
    }
  }
}
