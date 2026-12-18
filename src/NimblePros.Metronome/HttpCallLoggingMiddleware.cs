using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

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
      ILogger<HttpCallLoggingMiddleware> logger)
  {
    // Checked before the rest of the pipeline runs, as the combined middleware does, so a rewritten path
    // or later request state doesn't change which requests are tracked.
    var options = MetronomeOptionsSource.For(context);
    if (!options.ShouldTrack(context))
    {
      await _next(context);
      return;
    }

    await _next(context);

    if (httpCounter.CallCount > 0 || options.LogRequestsWithNoCalls)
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
