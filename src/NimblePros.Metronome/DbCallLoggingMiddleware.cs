using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace NimblePros.Metronome;

/// <summary>
/// Logs the number and total duration of the database calls made during each request.
/// Use <see cref="CombinedCallLoggingMiddleware"/> instead to log database and HTTP calls together.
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
      ILogger<DbCallLoggingMiddleware> logger)
  {
    await _next(context);

    if (dbCounter.CallCount > 0)
    {
      logger.LogInformation("Database calls: {DbCallCount}, Total time: {DbCallDuration} ms",
        dbCounter.CallCount, dbCounter.TotalTimeSpan.TotalMilliseconds);
    }
  }
}
