using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NimblePros.Metronome;

/// <summary>
/// Logs the number and total duration of the database calls made during each request.
/// Use <see cref="CombinedCallLoggingMiddleware"/> instead to log database and HTTP calls together.
/// Only the database thresholds in <see cref="MetronomeOptions"/> apply.
/// </summary>
public class DbCallLoggingMiddleware
{
  private readonly RequestDelegate _next;

  public DbCallLoggingMiddleware(RequestDelegate next)
  {
    _next = next;
  }

  public async Task InvokeAsync(
      HttpContext context,
      DbCallCounter dbCounter,
      ILogger<DbCallLoggingMiddleware> logger,
      IOptionsMonitor<MetronomeOptions> optionsMonitor)
  {
    await _next(context);

    var options = optionsMonitor.CurrentValue;
    if ((dbCounter.CallCount > 0 || options.LogRequestsWithNoCalls) && options.ShouldTrack(context))
    {
      var level = options.GetSummaryLevel(options.IsDbThresholdExceeded(dbCounter));
      if (level != LogLevel.None && logger.IsEnabled(level))
      {
        logger.Log(level, "Database calls: {DbCallCount}, Total time: {DbCallDuration} ms",
          dbCounter.CallCount, dbCounter.TotalTimeSpan.TotalMilliseconds);
      }
    }
  }
}
