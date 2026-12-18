using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace NimblePros.Metronome;

/// <summary>
/// Fails app startup when <see cref="MetronomeOptions"/> are invalid. This isn't done with <c>ValidateOnStart</c>
/// and a registered <see cref="IValidateOptions{TOptions}"/>, because those also run inside the configuration
/// reload callback, where an invalid reloaded value would throw on the thread doing the reload.
/// Later reloads are validated by <see cref="MetronomeOptionsSource"/> instead.
/// </summary>
internal sealed class MetronomeOptionsStartupValidator(IOptionsMonitor<MetronomeOptions> monitor) : IHostedService
{
  public Task StartAsync(CancellationToken cancellationToken)
  {
    var result = MetronomeOptionsValidator.Instance.Validate(Options.DefaultName, monitor.CurrentValue);
    if (result.Failed)
    {
      throw new OptionsValidationException(Options.DefaultName, typeof(MetronomeOptions), result.Failures);
    }
    return Task.CompletedTask;
  }

  public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
