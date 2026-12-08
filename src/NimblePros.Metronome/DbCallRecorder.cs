using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace NimblePros.Metronome;

internal static class DbCallRecorder
{
  /// <summary>Records a call on the current request's <see cref="DbCallCounter"/>, if there is a request.</summary>
  public static void RecordCall(IHttpContextAccessor accessor, TimeSpan duration)
  {
    try
    {
      accessor.HttpContext?.RequestServices?.GetService<DbCallCounter>()?.RecordCall(duration);
    }
    catch (ObjectDisposedException)
    {
      // The command finished just after its request ended (for example, work the request started but
      // didn't await) and the request's services were disposed. The command already succeeded, so it
      // isn't counted rather than failing it.
    }
  }
}
