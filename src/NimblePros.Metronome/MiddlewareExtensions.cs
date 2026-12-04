using Microsoft.AspNetCore.Builder;

namespace NimblePros.Metronome;

public static class MiddlewareExtensions
{
  /// <summary>
  /// Logs database and HTTP calls in a single log statement per request, and adds the
  /// <see cref="CombinedCallLoggingMiddleware.HeaderName"/> response header.
  /// </summary>
  public static IApplicationBuilder UseMetronomeLoggingMiddleware(this IApplicationBuilder builder)
  {
    return builder.UseMiddleware<CombinedCallLoggingMiddleware>();
  }

  /// <summary>
  /// Logs only the database calls made during each request.
  /// </summary>
  public static IApplicationBuilder UseMetronomeDbLoggingMiddleware(this IApplicationBuilder builder)
  {
    return builder.UseMiddleware<DbCallLoggingMiddleware>();
  }

  /// <summary>
  /// Logs only the HTTP calls made during each request.
  /// </summary>
  public static IApplicationBuilder UseMetronomeHttpLoggingMiddleware(this IApplicationBuilder builder)
  {
    return builder.UseMiddleware<HttpCallLoggingMiddleware>();
  }
}
