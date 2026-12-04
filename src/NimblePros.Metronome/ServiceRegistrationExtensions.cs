using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace NimblePros.Metronome;

public static class ServiceRegistrationExtensions
{
  public static IServiceCollection AddMetronome(this IServiceCollection services)
  {
    // The HTTP handler finds the request's counter through the current HttpContext.
    services.AddHttpContextAccessor();

    services.AddScoped<DbCallCountingInterceptor>();
    services.AddScoped<DbCallCounter>();

    // IHttpClientFactory creates handlers in its own scope and caches them, so they are transient.
    services.AddTransient<HttpCallCountingHandler>();
    services.AddScoped<HttpCallCounter>();

    return services;
  }

  /// <summary>
  /// Counts the calls made by this named or typed client. To count calls made by the default client from
  /// <c>IHttpClientFactory.CreateClient()</c>, use <c>services.AddHttpClient(Options.DefaultName).AddMetronomeHandler()</c>,
  /// or <see cref="AddMetronomeHandlerToAllHttpClients"/> to count every client.
  /// </summary>
  public static IHttpClientBuilder AddMetronomeHandler(this IHttpClientBuilder builder)
  {
    return builder.AddHttpMessageHandler<HttpCallCountingHandler>();
  }

  /// <summary>
  /// Counts the calls made by every client from <c>IHttpClientFactory</c>: the default client, and all
  /// named and typed clients, including those registered by other libraries. Clients that also call
  /// <see cref="AddMetronomeHandler"/> still count each call once. This handler is added before each
  /// client's own handlers, so for a client with a retry handler, the attempts are counted as one call.
  /// </summary>
  public static IServiceCollection AddMetronomeHandlerToAllHttpClients(this IServiceCollection services)
  {
    services.ConfigureHttpClientDefaults(builder => builder.AddMetronomeHandler());
    return services;
  }

  /// <summary>
  /// Adds the interceptor that counts this request's database calls. Use it with
  /// <c>AddDbContext((provider, options) =&gt; ...)</c>, which builds the options in the request scope.
  /// It isn't supported with <c>AddDbContextPool</c> or <c>AddDbContextFactory</c>, whose options are
  /// built once and shared across requests.
  /// </summary>
  public static DbContextOptionsBuilder AddMetronomeDbTracking(this DbContextOptionsBuilder builder, IServiceProvider provider)
  {
    return builder.AddInterceptors(provider.GetRequiredService<DbCallCountingInterceptor>());
  }
}
