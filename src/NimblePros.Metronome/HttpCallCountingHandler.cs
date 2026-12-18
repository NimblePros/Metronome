using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace NimblePros.Metronome;

public sealed class HttpCallCountingHandler : DelegatingHandler
{
  // Set while a request is passing through a counting handler, so that a client with the handler
  // added twice (for example by AddMetronomeHandlerToAllHttpClients and AddMetronomeHandler) counts
  // each call once. It's removed afterwards, so a retry that resends the request is counted again.
  private static readonly HttpRequestOptionsKey<bool> CountingKey = new("NimblePros.Metronome.Counting");

  private readonly IHttpContextAccessor _accessor;

  public HttpCallCountingHandler(IHttpContextAccessor accessor)
  {
    _accessor = accessor;
  }

  protected override async Task<HttpResponseMessage> SendAsync(
      HttpRequestMessage request, CancellationToken cancellationToken)
  {
    // Handlers are created by IHttpClientFactory outside the request scope, so the request's
    // counter is found through the current HttpContext. Calls made outside a request (hosted
    // services, startup code) have no counter and are passed through untracked, as are all calls
    // while MetronomeOptions.Enabled is off.
    var services = _accessor.HttpContext?.RequestServices;
    var counter = services is not null && MetronomeOptionsSource.IsEnabled(services)
      ? services.GetService<HttpCallCounter>()
      : null;
    if (counter is null || request.Options.TryGetValue(CountingKey, out _))
    {
      return await base.SendAsync(request, cancellationToken);
    }

    request.Options.Set(CountingKey, true);
    try
    {
      var stopwatch = Stopwatch.StartNew();
      var response = await base.SendAsync(request, cancellationToken);
      counter.RecordCall(stopwatch.Elapsed);
      return response;
    }
    finally
    {
      ((IDictionary<string, object?>)request.Options).Remove(CountingKey.Key);
    }
  }
}
