using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NimblePros.Metronome;

/// <summary>
/// Logs the number and total duration of the HTTP calls made during each request.
/// Use <see cref="CombinedCallLoggingMiddleware"/> instead to log database and HTTP calls together.
/// Only the HTTP thresholds in <see cref="MetronomeOptions"/> apply.
/// </summary>
public class HttpCallLoggingMiddleware
{
  private readonly RequestDelegate _next;

  public HttpCallLoggingMiddleware(RequestDelegate next)
  {
    _next = next;
  }

  public async Task InvokeAsync(
      HttpContext context,
      HttpCallCounter httpCounter,
      ILogger<HttpCallLoggingMiddleware> logger,
      IOptionsMonitor<MetronomeOptions> optionsMonitor)
  {
    await _next(context);

    var options = optionsMonitor.CurrentValue;
    if ((httpCounter.CallCount > 0 || options.LogRequestsWithNoCalls) && options.ShouldTrack(context))
    {
      var level = options.GetSummaryLevel(options.IsHttpThresholdExceeded(httpCounter));
      if (level != LogLevel.None && logger.IsEnabled(level))
      {
        logger.Log(level, "HTTP calls: {HttpCallCount}, Total time: {HttpCallDuration} ms",
          httpCounter.CallCount, httpCounter.TotalTimeSpan.TotalMilliseconds);
      }
    }
  }
}
