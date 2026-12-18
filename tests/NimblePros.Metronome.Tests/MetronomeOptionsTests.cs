using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Xunit;

namespace NimblePros.Metronome.Tests;

/// <summary>
/// Covers <see cref="MetronomeOptions"/>: how each option changes what the three middleware log and the
/// response header, binding from configuration, and validation at startup.
/// </summary>
public sealed class MetronomeOptionsTests : IAsyncDisposable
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

  private static void Combined(IApplicationBuilder app) => app.UseMetronomeLoggingMiddleware();

  private static void Separate(IApplicationBuilder app)
  {
    app.UseMetronomeDbLoggingMiddleware();
    app.UseMetronomeHttpLoggingMiddleware();
  }

  private Task<HttpClient> StartAppAsync(Action<MetronomeOptions> configure, Action<IApplicationBuilder>? useMiddleware = null) =>
    StartAppWithBuilderAsync(builder => builder.Services.AddMetronome(configure), useMiddleware);

  private async Task<HttpClient> StartAppWithBuilderAsync(
    Action<WebApplicationBuilder> addMetronome,
    Action<IApplicationBuilder>? useMiddleware = null)
  {
    await _sqlite.OpenAsync();

    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseTestServer();
    builder.Logging.ClearProviders();
    builder.Logging.SetMinimumLevel(LogLevel.Trace);
    builder.Logging.AddProvider(new FakeLoggerProvider(_logs));

    addMetronome(builder);
    builder.Services.AddDbContext<MetronomeIntegrationTests.TestDbContext>(options =>
      options.UseSqlite(_sqlite).AddMetronomeDbTracking());
    builder.Services.AddMetronomeHandlerToAllHttpClients();
    builder.Services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => new StubHandler()));

    _app = builder.Build();
    (useMiddleware ?? Combined)(_app);

    _app.MapGet("/db", async (MetronomeIntegrationTests.TestDbContext db) => await db.Items.CountAsync());
    _app.MapGet("/db-twice", async (MetronomeIntegrationTests.TestDbContext db) =>
      await db.Items.CountAsync() + await db.Items.CountAsync());
    _app.MapGet("/http", async (IHttpClientFactory factory) =>
    {
      await factory.CreateClient().GetAsync("http://stub.test/ping");
      return "ok";
    });
    _app.MapGet("/http-twice", async (IHttpClientFactory factory) =>
    {
      await factory.CreateClient().GetAsync("http://stub.test/ping");
      await factory.CreateClient().GetAsync("http://stub.test/ping");
      return "ok";
    });
    _app.MapGet("/db-and-http", async (MetronomeIntegrationTests.TestDbContext db, IHttpClientFactory factory) =>
    {
      await db.Items.CountAsync();
      await factory.CreateClient().GetAsync("http://stub.test/ping");
      return "ok";
    });
    _app.MapGet("/none", () => "ok");
    // Makes one call through the given component and returns the request's counts as "db,http".
    _app.MapGet("/count/{via}", async (string via, MetronomeIntegrationTests.TestDbContext db,
      IHttpClientFactory factory, DbCallCounter dbCounter, HttpCallCounter httpCounter) =>
    {
      switch (via)
      {
        case "ef":
          await db.Items.CountAsync();
          break;
        case "shared-interceptor":
          // Options built outside the app's container use the shared interceptor.
          var options = new DbContextOptionsBuilder<MetronomeIntegrationTests.TestDbContext>().UseSqlite(_sqlite);
          options.AddMetronomeDbTracking();
          await using (var shared = new MetronomeIntegrationTests.TestDbContext(options.Options))
          {
            await shared.Items.CountAsync();
          }
          break;
        case "wrapper":
          await using (var connection = _sqlite.WithMetronome(ownsConnection: false))
          await using (var command = connection.CreateCommand())
          {
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync();
          }
          break;
        case "http":
          await factory.CreateClient().GetAsync("http://stub.test/ping");
          break;
        default:
          throw new ArgumentOutOfRangeException(nameof(via));
      }
      return $"{dbCounter.CallCount},{httpCounter.CallCount}";
    });
    // Any other path makes one database call and one HTTP call.
    _app.MapGet("/{**path}", async (MetronomeIntegrationTests.TestDbContext db, IHttpClientFactory factory) =>
    {
      await db.Items.CountAsync();
      await factory.CreateClient().GetAsync("http://stub.test/ping");
      return "ok";
    });

    await _app.StartAsync();

    using (var scope = _app.Services.CreateScope())
    {
      await scope.ServiceProvider.GetRequiredService<MetronomeIntegrationTests.TestDbContext>().Database.EnsureCreatedAsync();
    }

    return _app.GetTestClient();
  }

  private IReadOnlyList<FakeLogRecord> LogsFrom<T>() =>
    _logs.GetSnapshot().Where(r => r.Category == typeof(T).FullName).ToList();

  private static async Task<HttpResponseMessage> GetOkAsync(HttpClient client, string path)
  {
    var response = await client.GetAsync(path);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    return response;
  }

  [Fact]
  public void Defaults_MatchTheBehaviorWithoutOptions()
  {
    var options = new MetronomeOptions();

    Assert.True(options.Enabled);
    Assert.Equal(LogLevel.Information, options.LogLevel);
    Assert.False(options.LogRequestsWithNoCalls);
    Assert.Null(options.DbCallCountWarningThreshold);
    Assert.Null(options.DbDurationWarningThreshold);
    Assert.Null(options.HttpCallCountWarningThreshold);
    Assert.Null(options.HttpDurationWarningThreshold);
    Assert.True(options.AddResponseHeader);
    Assert.Equal(CombinedCallLoggingMiddleware.HeaderName, options.ResponseHeaderName);
    Assert.Empty(options.ExcludePaths);
    Assert.Null(options.ShouldTrackRequest);
  }

  [Fact]
  public async Task AddMetronomeWithoutOptions_LogsAtInformationAndAddsTheHeader()
  {
    var client = await StartAppWithBuilderAsync(builder => builder.Services.AddMetronome());

    var response = await GetOkAsync(client, "/db-and-http");

    Assert.Equal(LogLevel.Information, Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>()).Level);
    Assert.True(response.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
  }

  [Fact]
  public async Task LogLevel_SetsTheLevelOfTheCombinedSummary()
  {
    var client = await StartAppAsync(options => options.LogLevel = LogLevel.Debug);

    await GetOkAsync(client, "/db-and-http");

    Assert.Equal(LogLevel.Debug, Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>()).Level);
  }

  [Fact]
  public async Task LogLevel_SetsTheLevelOfTheSeparateSummaries()
  {
    var client = await StartAppAsync(options => options.LogLevel = LogLevel.Trace, Separate);

    await GetOkAsync(client, "/db-and-http");

    Assert.Equal(LogLevel.Trace, Assert.Single(LogsFrom<DbCallLoggingMiddleware>()).Level);
    Assert.Equal(LogLevel.Trace, Assert.Single(LogsFrom<HttpCallLoggingMiddleware>()).Level);
  }

  [Fact]
  public async Task LogLevelNone_LogsNothing_EvenWhenAThresholdIsExceeded()
  {
    var client = await StartAppAsync(options =>
    {
      options.LogLevel = LogLevel.None;
      options.DbCallCountWarningThreshold = 1;
    });

    var response = await GetOkAsync(client, "/db-twice");

    Assert.Empty(LogsFrom<CombinedCallLoggingMiddleware>());
    Assert.True(response.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
  }

  [Fact]
  public async Task RequestsWithNoCalls_AreNotLoggedByDefault()
  {
    var client = await StartAppAsync(_ => { }, app =>
    {
      Combined(app);
      Separate(app);
    });

    await GetOkAsync(client, "/none");

    Assert.Empty(LogsFrom<CombinedCallLoggingMiddleware>());
    Assert.Empty(LogsFrom<DbCallLoggingMiddleware>());
    Assert.Empty(LogsFrom<HttpCallLoggingMiddleware>());
  }

  [Fact]
  public async Task LogRequestsWithNoCalls_LogsRequestsWithoutCalls()
  {
    var client = await StartAppAsync(options => options.LogRequestsWithNoCalls = true, app =>
    {
      Combined(app);
      Separate(app);
    });

    await GetOkAsync(client, "/none");

    Assert.Equal("0", Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>()).GetStructuredStateValue("DbCallCount"));
    Assert.Equal("0", Assert.Single(LogsFrom<DbCallLoggingMiddleware>()).GetStructuredStateValue("DbCallCount"));
    Assert.Equal("0", Assert.Single(LogsFrom<HttpCallLoggingMiddleware>()).GetStructuredStateValue("HttpCallCount"));
  }

  public static TheoryData<string, string> ExceededThresholds => new()
  {
    { "/db-twice", nameof(MetronomeOptions.DbCallCountWarningThreshold) },
    { "/db", nameof(MetronomeOptions.DbDurationWarningThreshold) },
    { "/http-twice", nameof(MetronomeOptions.HttpCallCountWarningThreshold) },
    { "/http", nameof(MetronomeOptions.HttpDurationWarningThreshold) },
  };

  // Count thresholds of 1 are exceeded by two calls; a duration of one tick is exceeded by any call.
  private static void SetLowThreshold(MetronomeOptions options, string threshold)
  {
    switch (threshold)
    {
      case nameof(MetronomeOptions.DbCallCountWarningThreshold): options.DbCallCountWarningThreshold = 1; break;
      case nameof(MetronomeOptions.DbDurationWarningThreshold): options.DbDurationWarningThreshold = TimeSpan.FromTicks(1); break;
      case nameof(MetronomeOptions.HttpCallCountWarningThreshold): options.HttpCallCountWarningThreshold = 1; break;
      case nameof(MetronomeOptions.HttpDurationWarningThreshold): options.HttpDurationWarningThreshold = TimeSpan.FromTicks(1); break;
      default: throw new ArgumentOutOfRangeException(nameof(threshold));
    }
  }

  [Theory]
  [MemberData(nameof(ExceededThresholds))]
  public async Task ExceededThreshold_LogsTheCombinedSummaryAtWarning(string path, string threshold)
  {
    var client = await StartAppAsync(options => SetLowThreshold(options, threshold));

    await GetOkAsync(client, path);

    Assert.Equal(LogLevel.Warning, Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>()).Level);
  }

  [Theory]
  [MemberData(nameof(ExceededThresholds))]
  public async Task ExceededThreshold_LogsOnlyThatKindsSeparateSummaryAtWarning(string path, string threshold)
  {
    var client = await StartAppAsync(options =>
    {
      options.LogRequestsWithNoCalls = true;
      SetLowThreshold(options, threshold);
    }, Separate);

    await GetOkAsync(client, path);

    var (exceeded, other) = threshold.StartsWith("Db", StringComparison.Ordinal)
      ? (LogsFrom<DbCallLoggingMiddleware>(), LogsFrom<HttpCallLoggingMiddleware>())
      : (LogsFrom<HttpCallLoggingMiddleware>(), LogsFrom<DbCallLoggingMiddleware>());
    Assert.Equal(LogLevel.Warning, Assert.Single(exceeded).Level);
    Assert.Equal(LogLevel.Information, Assert.Single(other).Level);
  }

  [Fact]
  public async Task ThresholdsNotExceeded_LogAtTheConfiguredLevel()
  {
    var client = await StartAppAsync(options =>
    {
      options.LogLevel = LogLevel.Debug;
      options.DbCallCountWarningThreshold = 2;
      options.DbDurationWarningThreshold = TimeSpan.FromHours(1);
      options.HttpCallCountWarningThreshold = 1;
      options.HttpDurationWarningThreshold = TimeSpan.FromHours(1);
    });

    await GetOkAsync(client, "/db-twice");
    await GetOkAsync(client, "/http");

    Assert.All(LogsFrom<CombinedCallLoggingMiddleware>(), log => Assert.Equal(LogLevel.Debug, log.Level));
    Assert.Equal(2, LogsFrom<CombinedCallLoggingMiddleware>().Count);
  }

  [Fact]
  public async Task ExceededThreshold_KeepsALogLevelAboveWarning()
  {
    var client = await StartAppAsync(options =>
    {
      options.LogLevel = LogLevel.Error;
      options.DbCallCountWarningThreshold = 1;
    });

    await GetOkAsync(client, "/db-twice");

    Assert.Equal(LogLevel.Error, Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>()).Level);
  }

  [Fact]
  public async Task AddResponseHeaderFalse_OmitsTheHeaderButStillLogs()
  {
    var client = await StartAppAsync(options => options.AddResponseHeader = false);

    var response = await GetOkAsync(client, "/db");

    Assert.False(response.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>());
  }

  [Fact]
  public async Task ResponseHeaderName_RenamesTheHeader()
  {
    var client = await StartAppAsync(options => options.ResponseHeaderName = "X-Metronome");

    var response = await GetOkAsync(client, "/db");

    Assert.False(response.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    var value = Assert.Single(response.Headers.GetValues("X-Metronome"));
    Assert.StartsWith("DbCallCount=1;", value);
  }

  [Theory]
  [InlineData("/health", false)]
  [InlineData("/health/ready", false)]
  [InlineData("/HEALTH", false)]
  [InlineData("/healthz", true)]
  [InlineData("/other", true)]
  public async Task ExcludePaths_SkipMatchingRequests(string path, bool tracked)
  {
    var client = await StartAppAsync(options =>
    {
      options.ExcludePaths = ["/health"];
      // Excluded requests aren't logged even with this on.
      options.LogRequestsWithNoCalls = true;
    }, app =>
    {
      Combined(app);
      Separate(app);
    });

    var response = await GetOkAsync(client, path);

    Assert.Equal(tracked, response.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    Assert.Equal(tracked ? 1 : 0, LogsFrom<CombinedCallLoggingMiddleware>().Count);
    Assert.Equal(tracked ? 1 : 0, LogsFrom<DbCallLoggingMiddleware>().Count);
    Assert.Equal(tracked ? 1 : 0, LogsFrom<HttpCallLoggingMiddleware>().Count);
  }

  [Fact]
  public async Task ShouldTrackRequest_SkipsRequestsItRejects()
  {
    var client = await StartAppAsync(options =>
      options.ShouldTrackRequest = context => !context.Request.Headers.ContainsKey("X-Skip"), app =>
      {
        Combined(app);
        Separate(app);
      });

    using var skipped = new HttpRequestMessage(HttpMethod.Get, "/db-and-http");
    skipped.Headers.Add("X-Skip", "1");
    var skippedResponse = await client.SendAsync(skipped);
    Assert.Equal(HttpStatusCode.OK, skippedResponse.StatusCode);
    Assert.False(skippedResponse.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    Assert.Empty(LogsFrom<CombinedCallLoggingMiddleware>());
    Assert.Empty(LogsFrom<DbCallLoggingMiddleware>());
    Assert.Empty(LogsFrom<HttpCallLoggingMiddleware>());

    var trackedResponse = await GetOkAsync(client, "/db-and-http");
    Assert.True(trackedResponse.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>());
    Assert.Single(LogsFrom<DbCallLoggingMiddleware>());
    Assert.Single(LogsFrom<HttpCallLoggingMiddleware>());
  }

  [Fact]
  public async Task Options_BindFromConfiguration()
  {
    var client = await StartAppWithBuilderAsync(builder =>
    {
      builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
      {
        ["Metronome:LogLevel"] = "Debug",
        ["Metronome:LogRequestsWithNoCalls"] = "true",
        ["Metronome:DbDurationWarningThreshold"] = "00:00:00.0000001",
        ["Metronome:AddResponseHeader"] = "true",
        ["Metronome:ResponseHeaderName"] = "X-Metronome",
        ["Metronome:ExcludePaths:0"] = "/health",
        ["Metronome:ExcludePaths:1"] = "/metrics",
      });
      builder.Services.AddMetronome(builder.Configuration.GetSection(MetronomeOptions.SectionName));
    });

    var options = _app!.Services.GetRequiredService<IOptions<MetronomeOptions>>().Value;
    Assert.Equal(["/health", "/metrics"], options.ExcludePaths);
    Assert.Equal(TimeSpan.FromTicks(1), options.DbDurationWarningThreshold);

    await GetOkAsync(client, "/none");
    var dbResponse = await GetOkAsync(client, "/db");
    var excludedResponse = await GetOkAsync(client, "/metrics");

    var logs = LogsFrom<CombinedCallLoggingMiddleware>();
    Assert.Equal([LogLevel.Debug, LogLevel.Warning], logs.Select(l => l.Level));
    Assert.True(dbResponse.Headers.Contains("X-Metronome"));
    Assert.False(excludedResponse.Headers.Contains("X-Metronome"));
  }

  public static TheoryData<string, string> CountingComponents => new()
  {
    { "ef", "1,0" },
    { "shared-interceptor", "1,0" },
    { "wrapper", "1,0" },
    { "http", "0,1" },
  };

  [Theory]
  [MemberData(nameof(CountingComponents))]
  public async Task Enabled_CountsCallsThroughEachComponent(string via, string expectedCounts)
  {
    var client = await StartAppAsync(_ => { });

    var response = await GetOkAsync(client, $"/count/{via}");

    Assert.Equal(expectedCounts, await response.Content.ReadAsStringAsync());
  }

  [Theory]
  [InlineData("ef")]
  [InlineData("shared-interceptor")]
  [InlineData("wrapper")]
  [InlineData("http")]
  public async Task EnabledFalse_StopsLoggingTheHeaderAndCounting(string via)
  {
    var client = await StartAppAsync(options =>
    {
      options.Enabled = false;
      options.LogRequestsWithNoCalls = true;
    }, app =>
    {
      Combined(app);
      Separate(app);
    });

    var response = await GetOkAsync(client, $"/count/{via}");

    Assert.Equal("0,0", await response.Content.ReadAsStringAsync());
    Assert.False(response.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    Assert.Empty(LogsFrom<CombinedCallLoggingMiddleware>());
    Assert.Empty(LogsFrom<DbCallLoggingMiddleware>());
    Assert.Empty(LogsFrom<HttpCallLoggingMiddleware>());
  }

  [Fact]
  public async Task Enabled_SwitchedInReloadedConfiguration_TakesEffectWithoutARestart()
  {
    var source = new ReloadableConfigurationSource();
    source.Provider.Set("Metronome:Enabled", "false");
    var client = await StartAppWithBuilderAsync(builder =>
    {
      ((IConfigurationBuilder)builder.Configuration).Add(source);
      builder.Services.AddMetronome(builder.Configuration.GetSection(MetronomeOptions.SectionName));
    });

    var off = await GetOkAsync(client, "/count/shared-interceptor");
    Assert.Equal("0,0", await off.Content.ReadAsStringAsync());
    Assert.False(off.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    Assert.Empty(LogsFrom<CombinedCallLoggingMiddleware>());

    source.Provider.SetAndReload("Metronome:Enabled", "true");
    var on = await GetOkAsync(client, "/count/shared-interceptor");
    Assert.Equal("1,0", await on.Content.ReadAsStringAsync());
    Assert.True(on.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>());

    source.Provider.SetAndReload("Metronome:Enabled", "false");
    var offAgain = await GetOkAsync(client, "/count/http");
    Assert.Equal("0,0", await offAgain.Content.ReadAsStringAsync());
    Assert.False(offAgain.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>());
  }

  public static TheoryData<Action<MetronomeOptions>, string> InvalidOptions => new()
  {
    { o => o.DbCallCountWarningThreshold = 0, nameof(MetronomeOptions.DbCallCountWarningThreshold) },
    { o => o.HttpCallCountWarningThreshold = -1, nameof(MetronomeOptions.HttpCallCountWarningThreshold) },
    { o => o.DbDurationWarningThreshold = TimeSpan.Zero, nameof(MetronomeOptions.DbDurationWarningThreshold) },
    { o => o.HttpDurationWarningThreshold = TimeSpan.FromSeconds(-1), nameof(MetronomeOptions.HttpDurationWarningThreshold) },
    { o => o.ResponseHeaderName = "", nameof(MetronomeOptions.ResponseHeaderName) },
    { o => o.ResponseHeaderName = "Bad Header", nameof(MetronomeOptions.ResponseHeaderName) },
    { o => o.ResponseHeaderName = "Bad:Header", nameof(MetronomeOptions.ResponseHeaderName) },
    { o => o.ExcludePaths = ["health"], nameof(MetronomeOptions.ExcludePaths) },
    { o => o.ResponseHeaderName = "Content-Type", nameof(MetronomeOptions.ResponseHeaderName) },
    { o => o.ResponseHeaderName = "set-cookie", nameof(MetronomeOptions.ResponseHeaderName) },
    { o => o.ExcludePaths = [""], nameof(MetronomeOptions.ExcludePaths) },
    { o => o.ExcludePaths = ["/health/"], nameof(MetronomeOptions.ExcludePaths) },
    { o => o.ExcludePaths = ["/"], nameof(MetronomeOptions.ExcludePaths) },
    { o => o.LogLevel = (LogLevel)42, nameof(MetronomeOptions.LogLevel) },
  };

  [Theory]
  [MemberData(nameof(InvalidOptions))]
  public async Task InvalidOptions_FailAtStartup(Action<MetronomeOptions> configure, string optionName)
  {
    var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => StartAppAsync(configure));

    Assert.Contains(optionName, exception.Message);
  }

  [Fact]
  public async Task InvalidConfiguration_FailsAtStartup()
  {
    var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => StartAppWithBuilderAsync(builder =>
    {
      builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
      {
        ["Metronome:DbCallCountWarningThreshold"] = "0",
      });
      builder.Services.AddMetronome(builder.Configuration.GetSection(MetronomeOptions.SectionName));
    }));

    Assert.Contains(nameof(MetronomeOptions.DbCallCountWarningThreshold), exception.Message);
  }

  [Fact]
  public async Task ReloadedConfiguration_AppliesToLaterRequests_AndInvalidValuesKeepTheLastValidOptions()
  {
    var source = new ReloadableConfigurationSource();
    var client = await StartAppWithBuilderAsync(builder =>
    {
      ((IConfigurationBuilder)builder.Configuration).Add(source);
      builder.Services.AddMetronome(builder.Configuration.GetSection(MetronomeOptions.SectionName));
    });

    await GetOkAsync(client, "/db");
    source.Provider.SetAndReload("Metronome:LogLevel", "Debug");
    await GetOkAsync(client, "/db");

    // Invalid values from a reload don't fail requests; the last valid options (Debug) are kept.
    source.Provider.SetAndReload("Metronome:DbCallCountWarningThreshold", "0");
    await GetOkAsync(client, "/db");
    var response = await GetOkAsync(client, "/db");

    Assert.True(response.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
    Assert.Equal(
      [LogLevel.Information, LogLevel.Debug, LogLevel.Debug, LogLevel.Debug],
      LogsFrom<CombinedCallLoggingMiddleware>().Select(l => l.Level));
    // Logged once for the invalid options, not once per request.
    var warning = Assert.Single(LogsFrom<MetronomeOptionsSource>());
    Assert.Equal(LogLevel.Warning, warning.Level);
    Assert.Contains(nameof(MetronomeOptions.DbCallCountWarningThreshold), warning.Message);
  }

  [Fact]
  public async Task AddMetronome_CalledTwice_CombinesTheOptions()
  {
    var client = await StartAppWithBuilderAsync(builder =>
    {
      builder.Services.AddMetronome(options => options.LogLevel = LogLevel.Debug);
      builder.Services.AddMetronome(options => options.AddResponseHeader = false);
    });

    var response = await GetOkAsync(client, "/db");

    Assert.Equal(LogLevel.Debug, Assert.Single(LogsFrom<CombinedCallLoggingMiddleware>()).Level);
    Assert.False(response.Headers.Contains(CombinedCallLoggingMiddleware.HeaderName));
  }

  private sealed class ReloadableConfigurationSource : IConfigurationSource
  {
    public ReloadableConfigurationProvider Provider { get; } = new();

    public IConfigurationProvider Build(IConfigurationBuilder builder) => Provider;
  }

  private sealed class ReloadableConfigurationProvider : ConfigurationProvider
  {
    public void SetAndReload(string key, string value)
    {
      Data[key] = value;
      OnReload();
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
