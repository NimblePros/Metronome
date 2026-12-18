using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NimblePros.Metronome;

/// <summary>
/// Gives the middleware the current <see cref="MetronomeOptions"/>. Options are validated when the app starts,
/// but a reloaded configuration source can later hold invalid values. A diagnostics package shouldn't fail
/// requests over that, so the last valid options are kept and a warning is logged instead.
/// </summary>
internal sealed class MetronomeOptionsSource
{
  private sealed record Snapshot(MetronomeOptions Current, MetronomeOptions Valid);

  private readonly IOptionsMonitor<MetronomeOptions> _monitor;
  private readonly ILogger<MetronomeOptionsSource> _logger;
  private volatile Snapshot? _snapshot;
  private volatile bool _bindFailureLogged;

  public MetronomeOptionsSource(IOptionsMonitor<MetronomeOptions> monitor, ILogger<MetronomeOptionsSource> logger)
  {
    _monitor = monitor;
    _logger = logger;
  }

  public MetronomeOptions Current
  {
    get
    {
      MetronomeOptions options;
      try
      {
        options = _monitor.CurrentValue;
        _bindFailureLogged = false;
      }
      catch (InvalidOperationException ex)
      {
        // The binder couldn't convert a reloaded value, for example a LogLevel that isn't a log level.
        if (!_bindFailureLogged)
        {
          _bindFailureLogged = true;
          _logger.LogWarning(ex, "Metronome options couldn't be read from configuration; the last valid options are used until they're fixed.");
        }
        return _snapshot?.Valid ?? new MetronomeOptions();
      }

      // The monitor returns the same instance until the configuration changes, so each instance is validated once.
      var snapshot = _snapshot;
      if (snapshot is not null && ReferenceEquals(snapshot.Current, options))
      {
        return snapshot.Valid;
      }

      var result = MetronomeOptionsValidator.Instance.Validate(Options.DefaultName, options);
      var valid = options;
      if (result.Failed)
      {
        _logger.LogWarning("Metronome options are invalid; the last valid options are used until they're fixed. {Failures}", result.FailureMessage);
        valid = snapshot?.Valid ?? new MetronomeOptions();
      }

      _snapshot = new Snapshot(options, valid);
      return valid;
    }
  }

  public static MetronomeOptions For(HttpContext context) =>
    context.RequestServices.GetRequiredService<MetronomeOptionsSource>().Current;

  /// <summary>
  /// Whether calls should be counted, read from <paramref name="requestServices"/> so that components built
  /// outside the app's container (such as the shared EF Core interceptor) see the app's options.
  /// </summary>
  public static bool IsEnabled(IServiceProvider requestServices) =>
    requestServices.GetService<MetronomeOptionsSource>()?.Current.Enabled ?? true;
}
