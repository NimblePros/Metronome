using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace NimblePros.Metronome;

/// <summary>
/// Logs the number and total duration of the HTTP calls made during each request.
/// Use <see cref="CombinedCallLoggingMiddleware"/> instead to log database and HTTP calls together.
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
    await _next(context);

    if (httpCounter.CallCount > 0)
    {
      logger.LogInformation("HTTP calls: {HttpCallCount}, Total time: {HttpCallDuration} ms",
        httpCounter.CallCount, httpCounter.TotalTimeSpan.TotalMilliseconds);
    }
  }
}
