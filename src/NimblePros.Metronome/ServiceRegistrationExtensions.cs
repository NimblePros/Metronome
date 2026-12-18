using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace NimblePros.Metronome;

public static class ServiceRegistrationExtensions
{
  /// <summary>
  /// Registers the services that count each request's database and HTTP calls, with the default
  /// <see cref="MetronomeOptions"/>.
  /// </summary>
  public static IServiceCollection AddMetronome(this IServiceCollection services)
  {
    services.AddOptions<MetronomeOptions>();
    services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, MetronomeOptionsStartupValidator>());
    services.TryAddSingleton<MetronomeOptionsSource>();

    // The DB interceptor and HTTP handler find the request's counters through the current HttpContext.
    services.AddHttpContextAccessor();

    // A singleton, so contexts whose options are built once (pooled or from a factory) can use it.
    services.AddSingleton<DbCallCountingInterceptor>();
    services.AddScoped<DbCallCounter>();

    // IHttpClientFactory creates handlers in its own scope and caches them, so they are transient.
    services.AddTransient<HttpCallCountingHandler>();
    services.AddScoped<HttpCallCounter>();

    return services;
  }

  /// <summary>
  /// Registers the services that count each request's database and HTTP calls, and sets <see cref="MetronomeOptions"/> in code.
  /// </summary>
  public static IServiceCollection AddMetronome(this IServiceCollection services, Action<MetronomeOptions> configure)
  {
    ArgumentNullException.ThrowIfNull(configure);
    services.AddMetronome();
    services.Configure(configure);
    return services;
  }

  /// <summary>
  /// Registers the services that count each request's database and HTTP calls, and binds <see cref="MetronomeOptions"/>
  /// from <paramref name="configuration"/>. Pass the section that holds the options, usually
  /// <c>builder.Configuration.GetSection("Metronome")</c> (<see cref="MetronomeOptions.SectionName"/>), not the
  /// configuration root. Changes to a reloadable source apply to later requests; if a reload makes the options
  /// invalid, a warning is logged and the last valid options are kept.
  /// </summary>
  public static IServiceCollection AddMetronome(this IServiceCollection services, IConfiguration configuration)
  {
    ArgumentNullException.ThrowIfNull(configuration);
    services.AddMetronome();
    services.Configure<MetronomeOptions>(configuration);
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

  // Used when the options are built without an application service provider. HttpContextAccessor keeps the
  // current HttpContext in a static AsyncLocal, so this instance sees the request set on the registered one.
  private static readonly DbCallCountingInterceptor SharedInterceptor = new(new HttpContextAccessor());

  /// <summary>
  /// Adds the interceptor that counts each request's database calls. Works with <c>AddDbContext</c>,
  /// <c>AddDbContextPool</c>, <c>AddDbContextFactory</c>, and <c>AddPooledDbContextFactory</c>, without needing
  /// the service provider. <see cref="AddMetronome"/> must also be called, so that the current request can be found.
  /// </summary>
  public static DbContextOptionsBuilder AddMetronomeDbTracking(this DbContextOptionsBuilder builder)
  {
    // AddDbContext and its variants set the application service provider before running the options action,
    // so the interceptor registered by AddMetronome, which uses the app's IHttpContextAccessor, is used.
    var interceptor = builder.Options.FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider?
      .GetService<DbCallCountingInterceptor>();
    return builder.AddInterceptors(interceptor ?? SharedInterceptor);
  }

  /// <summary>
  /// Adds the interceptor registered by <see cref="AddMetronome"/> that counts each request's database
  /// calls. Kept for compatibility; the overload without <paramref name="provider"/> does the same and
  /// doesn't need the provider.
  /// </summary>
  public static DbContextOptionsBuilder AddMetronomeDbTracking(this DbContextOptionsBuilder builder, IServiceProvider provider)
  {
    return builder.AddInterceptors(provider.GetRequiredService<DbCallCountingInterceptor>());
  }
}
