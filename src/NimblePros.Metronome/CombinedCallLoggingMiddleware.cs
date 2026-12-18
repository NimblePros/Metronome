using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NimblePros.Metronome;

/// <summary>
/// Logs the database and HTTP calls made during each request in a single log statement, and adds
/// them to the <see cref="MetronomeOptions.ResponseHeaderName"/> response header (<see cref="HeaderName"/> by default).
/// </summary>
public class CombinedCallLoggingMiddleware
{
  /// <summary>
  /// The default name of the response header that holds the call counts and durations for the request.
  /// Change it with <see cref="MetronomeOptions.ResponseHeaderName"/>.
  /// </summary>
  public const string HeaderName = "NimblePros.Metronome";

  private readonly RequestDelegate _next;

  public CombinedCallLoggingMiddleware(RequestDelegate next)
  {
    _next = next;
  }

  public async Task InvokeAsync(
      HttpContext context,
      DbCallCounter dbCounter,
      HttpCallCounter httpCounter,
      ILogger<CombinedCallLoggingMiddleware> logger,
      IOptionsMonitor<MetronomeOptions> optionsMonitor)
  {
    var options = optionsMonitor.CurrentValue;
    if (!options.ShouldTrack(context))
    {
      await _next(context);
      return;
    }

    if (options.AddResponseHeader)
    {
      var headerName = options.ResponseHeaderName;
      context.Response.OnStarting(() =>
      {
        context.Response.Headers[headerName] = FormatHeader(dbCounter, httpCounter);
        return Task.CompletedTask;
      });
    }

    await _next(context);

    if (dbCounter.CallCount > 0 || httpCounter.CallCount > 0 || options.LogRequestsWithNoCalls)
    {
      var level = options.GetSummaryLevel(
        options.IsDbThresholdExceeded(dbCounter) || options.IsHttpThresholdExceeded(httpCounter));
      if (level != LogLevel.None && logger.IsEnabled(level))
      {
        logger.Log(level,
          "Database calls: {DbCallCount}, Database time: {DbCallDuration} ms, HTTP calls: {HttpCallCount}, HTTP time: {HttpCallDuration} ms",
          dbCounter.CallCount, dbCounter.TotalTimeSpan.TotalMilliseconds,
          httpCounter.CallCount, httpCounter.TotalTimeSpan.TotalMilliseconds);
      }
    }
  }

  /// <summary>
  /// Formats the header value, for example <c>DbCallCount=2;DbCallDuration=6.4678ms;HttpCallCount=1;HttpCallDuration=222.3137ms</c>.
  /// Numbers always use the invariant culture so the value parses the same way everywhere.
  /// </summary>
  internal static string FormatHeader(DbCallCounter dbCounter, HttpCallCounter httpCounter) =>
    string.Create(CultureInfo.InvariantCulture,
      $"DbCallCount={dbCounter.CallCount};DbCallDuration={dbCounter.TotalTimeSpan.TotalMilliseconds}ms;HttpCallCount={httpCounter.CallCount};HttpCallDuration={httpCounter.TotalTimeSpan.TotalMilliseconds}ms");
}
