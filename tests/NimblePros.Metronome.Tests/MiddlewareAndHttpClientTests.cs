using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Xunit;

namespace NimblePros.Metronome.Tests;

/// <summary>
/// Covers the separate DB and HTTP logging middleware, and the ways of adding the handler to
/// IHttpClientFactory clients. Each test builds its own app, since the services and pipeline differ.
/// </summary>
public sealed class MiddlewareAndHttpClientTests : IAsyncDisposable
{
  private readonly SqliteConnection _sqlite = new("Data Source=:memory:");
  private readonly FakeLogCollector _logs = new();
  private WebApplication? _app;

  public async ValueTask DisposeAsync()
  {
    if (_app is not null)
    {
      await _app.DisposeAsync();
    }
    await _sqlite.DisposeAsync();
  }

  private async Task<HttpClient> StartAppAsync(
    Action<IServiceCollection> configureServices,
    Action<IApplicationBuilder> useMiddleware)
  {
    await _sqlite.OpenAsync();

    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseTestServer();
    builder.Logging.ClearProviders();
    builder.Logging.AddProvider(new FakeLoggerProvider(_logs));

    builder.Services.AddMetronome();
    builder.Services.AddDbContext<MetronomeIntegrationTests.TestDbContext>((provider, options) =>
      options.UseSqlite(_sqlite).AddMetronomeDbTracking(provider));
    configureServices(builder.Services);

    _app = builder.Build();
    useMiddleware(_app);

    _app.MapGet("/db-and-http", async (MetronomeIntegrationTests.TestDbContext db, IHttpClientFactory factory) =>
    {
      await db.Items.CountAsync();
      await CreateStubClient(factory, Options.DefaultName).GetAsync("ping");
      return "ok";
    });
    _app.MapGet("/none", () => "ok");
    _app.MapGet("/client/{name}", async (string name, IHttpClientFactory factory) =>
    {
      await CreateStubClient(factory, name == "default" ? Options.DefaultName : name).GetAsync("ping");
      return "ok";
    });

    await _app.StartAsync();

    using (var scope = _app.Services.CreateScope())
    {
      await scope.ServiceProvider.GetRequiredService<MetronomeIntegrationTests.TestDbContext>().Database.EnsureCreatedAsync();
    }

    return _app.GetTestClient();
  }

  private static HttpClient CreateStubClient(IHttpClientFactory factory, string name)
  {
    var client = factory.CreateClient(name);
    client.BaseAddress = new Uri("http://stub.test/");
    return client;
  }

  private static void UseStubPrimaryHandler(IServiceCollection services) =>
    services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => new StubHandler()));

  private static string HttpCallCount(HttpResponseMessage response)
  {
    var value = Assert.Single(response.Headers.GetValues(CombinedCallLoggingMiddleware.HeaderName));
    return value.Split(';').Select(p => p.Split('=')).Single(p => p[0] == "HttpCallCount")[1];
  }

  private IReadOnlyList<FakeLogRecord> LogsFrom<T>() =>
    _logs.GetSnapshot().Where(r => r.Category == typeof(T).FullName).ToList();

  [Fact]
  public async Task DbLoggingMiddleware_LogsOnlyDatabaseCalls()
  {
    var client = await StartAppAsync(
      services =>
      {
        UseStubPrimaryHandler(services);
        services.AddHttpClient(Options.DefaultName).AddMetronomeHandler();
      },
      app => app.UseMetronomeDbLoggingMiddleware());

    var response = await client.GetAsync("/db-and-http");

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var log = Assert.Single(LogsFrom<DbCallLoggingMiddleware>());
    Assert.Equal(LogLevel.Information, log.Level);
    Assert.Equal("1", log.GetStructuredStateValue("DbCallCount"));
    Assert.Null(log.GetStructuredStateValue("HttpCallCount"));
    Assert.Empty(LogsFrom<HttpCallLoggingMiddleware>());
    Assert.Empty(LogsFrom<CombinedCallLoggingMiddleware>());
    Assert.False(response.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
  }

  [Fact]
  public async Task HttpLoggingMiddleware_LogsOnlyHttpCalls()
  {
    var client = await StartAppAsync(
      services =>
      {
        UseStubPrimaryHandler(services);
        services.AddHttpClient(Options.DefaultName).AddMetronomeHandler();
      },
      app => app.UseMetronomeHttpLoggingMiddleware());

    var response = await client.GetAsync("/db-and-http");

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var log = Assert.Single(LogsFrom<HttpCallLoggingMiddleware>());
    Assert.Equal(LogLevel.Information, log.Level);
    Assert.Equal("1", log.GetStructuredStateValue("HttpCallCount"));
    Assert.Null(log.GetStructuredStateValue("DbCallCount"));
    Assert.Empty(LogsFrom<DbCallLoggingMiddleware>());
    Assert.Empty(LogsFrom<CombinedCallLoggingMiddleware>());
  }

  [Fact]
  public async Task SeparateMiddleware_LogNothingWhenNoCallsAreMade()
  {
    var client = await StartAppAsync(
      services =>
      {
        services.AddMetronomeHandlerToAllHttpClients();
        UseStubPrimaryHandler(services);
      },
      app =>
      {
        app.UseMetronomeDbLoggingMiddleware();
        app.UseMetronomeHttpLoggingMiddleware();
      });

    var response = await client.GetAsync("/none");

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Empty(LogsFrom<DbCallLoggingMiddleware>());
    Assert.Empty(LogsFrom<HttpCallLoggingMiddleware>());
  }

  [Fact]
  public async Task DefaultClient_IsCounted_WhenRegisteredWithDefaultName()
  {
    var client = await StartAppAsync(
      services =>
      {
        UseStubPrimaryHandler(services);
        services.AddHttpClient(Options.DefaultName).AddMetronomeHandler();
        services.AddHttpClient("other");
      },
      app => app.UseMetronomeLoggingMiddleware());

    Assert.Equal("1", HttpCallCount(await client.GetAsync("/client/default")));
    Assert.Equal("0", HttpCallCount(await client.GetAsync("/client/other")));
  }

  [Fact]
  public async Task AllClients_AreCounted_WithAddMetronomeHandlerToAllHttpClients()
  {
    var client = await StartAppAsync(
      services =>
      {
        services.AddMetronomeHandlerToAllHttpClients();
        UseStubPrimaryHandler(services);
        services.AddHttpClient();
        services.AddHttpClient("named");
      },
      app => app.UseMetronomeLoggingMiddleware());

    Assert.Equal("1", HttpCallCount(await client.GetAsync("/client/default")));
    Assert.Equal("1", HttpCallCount(await client.GetAsync("/client/named")));
    Assert.Equal("1", HttpCallCount(await client.GetAsync("/client/unregistered")));
  }

  [Fact]
  public async Task ClientWithHandlerAddedTwice_CountsEachCallOnce()
  {
    var client = await StartAppAsync(
      services =>
      {
        services.AddMetronomeHandlerToAllHttpClients();
        UseStubPrimaryHandler(services);
        services.AddHttpClient("twice").AddMetronomeHandler();
      },
      app => app.UseMetronomeLoggingMiddleware());

    Assert.Equal("1", HttpCallCount(await client.GetAsync("/client/twice")));
  }

  [Fact]
  public async Task RequestResentThroughHandler_IsCountedEachTime()
  {
    var client = await StartAppAsync(
      services =>
      {
        UseStubPrimaryHandler(services);
        services.AddTransient<ResendHandler>();
        // The resend handler is outside the counting handler, like a retry policy.
        services.AddHttpClient("retry")
          .AddHttpMessageHandler<ResendHandler>()
          .AddMetronomeHandler();
      },
      app => app.UseMetronomeLoggingMiddleware());

    Assert.Equal("2", HttpCallCount(await client.GetAsync("/client/retry")));
  }

  private sealed class ResendHandler : DelegatingHandler
  {
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      (await base.SendAsync(request, cancellationToken)).Dispose();
      return await base.SendAsync(request, cancellationToken);
    }
  }

  private sealed class StubHandler : HttpMessageHandler
  {
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      await Task.Yield();
      return new HttpResponseMessage(HttpStatusCode.OK);
    }
  }
}
