using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace NimblePros.Metronome;

/// <summary>
/// Options for the Metronome logging middleware. Set them in code with
/// <see cref="ServiceRegistrationExtensions.AddMetronome(Microsoft.Extensions.DependencyInjection.IServiceCollection, Action{MetronomeOptions})"/>,
/// or bind them from configuration with
/// <see cref="ServiceRegistrationExtensions.AddMetronome(Microsoft.Extensions.DependencyInjection.IServiceCollection, Microsoft.Extensions.Configuration.IConfiguration)"/>.
/// The defaults match the behavior of <see cref="ServiceRegistrationExtensions.AddMetronome(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/>.
/// </summary>
public class MetronomeOptions
{
  /// <summary>The default configuration section name, <c>Metronome</c>.</summary>
  public const string SectionName = "Metronome";

  /// <summary>
  /// Turns Metronome on or off. Defaults to <see langword="true"/>. When <see langword="false"/>, the middleware
  /// passes requests straight through, without logging or adding the response header, and database and HTTP
  /// calls aren't counted. Bound from a reloadable configuration source, it can be switched without a restart.
  /// </summary>
  public bool Enabled { get; set; } = true;

  /// <summary>
  /// The level of each request's summary log line. Defaults to <see cref="LogLevel.Information"/>.
  /// <see cref="LogLevel.None"/> turns the summary off, even when a threshold is exceeded.
  /// </summary>
  public LogLevel LogLevel { get; set; } = LogLevel.Information;

  /// <summary>
  /// Whether to log the summary for requests that make no calls. Defaults to <see langword="false"/>.
  /// Turning it on helps confirm that Metronome is wired up.
  /// </summary>
  public bool LogRequestsWithNoCalls { get; set; }

  /// <summary>
  /// When a request makes more database calls than this, its summary is logged at <see cref="LogLevel.Warning"/>.
  /// <see langword="null"/> (the default) means no threshold.
  /// </summary>
  public int? DbCallCountWarningThreshold { get; set; }

  /// <summary>
  /// When a request's database calls take longer than this in total, its summary is logged at
  /// <see cref="LogLevel.Warning"/>. <see langword="null"/> (the default) means no threshold.
  /// </summary>
  public TimeSpan? DbDurationWarningThreshold { get; set; }

  /// <summary>
  /// When a request makes more HTTP calls than this, its summary is logged at <see cref="LogLevel.Warning"/>.
  /// <see langword="null"/> (the default) means no threshold.
  /// </summary>
  public int? HttpCallCountWarningThreshold { get; set; }

  /// <summary>
  /// When a request's HTTP calls take longer than this in total, its summary is logged at
  /// <see cref="LogLevel.Warning"/>. <see langword="null"/> (the default) means no threshold.
  /// </summary>
  public TimeSpan? HttpDurationWarningThreshold { get; set; }

  /// <summary>
  /// Whether <see cref="MiddlewareExtensions.UseMetronomeLoggingMiddleware"/> adds the response header.
  /// Defaults to <see langword="true"/>.
  /// </summary>
  public bool AddResponseHeader { get; set; } = true;

  /// <summary>
  /// The name of the response header added by <see cref="MiddlewareExtensions.UseMetronomeLoggingMiddleware"/>.
  /// Defaults to <see cref="CombinedCallLoggingMiddleware.HeaderName"/>. It can't be a standard header, such as <c>Content-Type</c>.
  /// </summary>
  public string ResponseHeaderName { get; set; } = CombinedCallLoggingMiddleware.HeaderName;

  /// <summary>
  /// Path prefixes, such as <c>/health</c>, of requests that aren't logged or given the response header.
  /// Each must start with <c>/</c> and must not end with <c>/</c>. They match whole path segments, ignoring case, so <c>/health</c> matches
  /// <c>/health</c> and <c>/health/ready</c> but not <c>/healthz</c>.
  /// </summary>
  public string[] ExcludePaths { get; set; } = [];

  /// <summary>
  /// Return <see langword="false"/> for requests that shouldn't be logged or given the response header.
  /// Can only be set in code. Requests matching <see cref="ExcludePaths"/> are skipped without calling it.
  /// </summary>
  public Func<HttpContext, bool>? ShouldTrackRequest { get; set; }

  internal bool ShouldTrack(HttpContext context)
  {
    if (!Enabled)
    {
      return false;
    }

    var path = context.Request.Path;
    foreach (var excluded in ExcludePaths)
    {
      if (path.StartsWithSegments(excluded, StringComparison.OrdinalIgnoreCase))
      {
        return false;
      }
    }

    return ShouldTrackRequest?.Invoke(context) ?? true;
  }

  internal bool IsDbThresholdExceeded(DbCallCounter counter) =>
    counter.CallCount > DbCallCountWarningThreshold || counter.TotalTimeSpan > DbDurationWarningThreshold;

  internal bool IsHttpThresholdExceeded(HttpCallCounter counter) =>
    counter.CallCount > HttpCallCountWarningThreshold || counter.TotalTimeSpan > HttpDurationWarningThreshold;

  /// <summary>The level to log a summary at: at least <see cref="LogLevel.Warning"/> when a threshold is exceeded.</summary>
  internal LogLevel GetSummaryLevel(bool thresholdExceeded) =>
    thresholdExceeded && LogLevel < LogLevel.Warning ? LogLevel.Warning : LogLevel;
}
