using Microsoft.Extensions.Options;

namespace NimblePros.Metronome;

/// <summary>Validates <see cref="MetronomeOptions"/> when the app starts.</summary>
internal sealed class MetronomeOptionsValidator : IValidateOptions<MetronomeOptions>
{
  public ValidateOptionsResult Validate(string? name, MetronomeOptions options)
  {
    var failures = new List<string>();

    CheckCount(options.DbCallCountWarningThreshold, nameof(MetronomeOptions.DbCallCountWarningThreshold), failures);
    CheckCount(options.HttpCallCountWarningThreshold, nameof(MetronomeOptions.HttpCallCountWarningThreshold), failures);
    CheckDuration(options.DbDurationWarningThreshold, nameof(MetronomeOptions.DbDurationWarningThreshold), failures);
    CheckDuration(options.HttpDurationWarningThreshold, nameof(MetronomeOptions.HttpDurationWarningThreshold), failures);

    if (!Enum.IsDefined(options.LogLevel))
    {
      failures.Add($"{nameof(MetronomeOptions.LogLevel)} '{options.LogLevel}' is not a valid log level.");
    }

    if (!IsToken(options.ResponseHeaderName))
    {
      failures.Add($"{nameof(MetronomeOptions.ResponseHeaderName)} '{options.ResponseHeaderName}' is not a valid HTTP header name.");
    }

    if (options.ExcludePaths is null)
    {
      failures.Add($"{nameof(MetronomeOptions.ExcludePaths)} must not be null.");
    }
    else
    {
      foreach (var path in options.ExcludePaths)
      {
        if (string.IsNullOrEmpty(path) || path[0] != '/')
        {
          failures.Add($"{nameof(MetronomeOptions.ExcludePaths)} entry '{path}' must start with '/'.");
        }
      }
    }

    return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
  }

  private static void CheckCount(int? value, string name, List<string> failures)
  {
    if (value <= 0)
    {
      failures.Add($"{name} must be greater than 0.");
    }
  }

  private static void CheckDuration(TimeSpan? value, string name, List<string> failures)
  {
    if (value <= TimeSpan.Zero)
    {
      failures.Add($"{name} must be greater than zero.");
    }
  }

  // RFC 9110 token: one or more tchar.
  private static bool IsToken(string? value)
  {
    if (string.IsNullOrEmpty(value))
    {
      return false;
    }

    foreach (var c in value)
    {
      if (!(char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c)))
      {
        return false;
      }
    }

    return true;
  }
}
