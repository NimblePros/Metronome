using System.Reflection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace NimblePros.Metronome;

/// <summary>
/// Validates <see cref="MetronomeOptions"/>, at startup (<see cref="MetronomeOptionsStartupValidator"/>) and after
/// each configuration reload (<see cref="MetronomeOptionsSource"/>).
/// </summary>
internal sealed class MetronomeOptionsValidator : IValidateOptions<MetronomeOptions>
{
  public static readonly MetronomeOptionsValidator Instance = new();

  // Standard headers, such as Content-Type or Set-Cookie, that the header would overwrite.
  private static readonly HashSet<string> StandardHeaderNames = typeof(HeaderNames)
    .GetFields(BindingFlags.Public | BindingFlags.Static)
    .Where(f => f.FieldType == typeof(string))
    .Select(f => (string)f.GetValue(null)!)
    .ToHashSet(StringComparer.OrdinalIgnoreCase);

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
    else if (StandardHeaderNames.Contains(options.ResponseHeaderName))
    {
      failures.Add($"{nameof(MetronomeOptions.ResponseHeaderName)} '{options.ResponseHeaderName}' is a standard HTTP header, which it would overwrite.");
    }

    if (options.ExcludePaths is null)
    {
      failures.Add($"{nameof(MetronomeOptions.ExcludePaths)} must not be null.");
    }
    else
    {
      foreach (var path in options.ExcludePaths)
      {
        // A trailing '/' wouldn't match the path without it ("/health/" doesn't match "/health"), and "/" alone
        // would exclude every request.
        if (string.IsNullOrEmpty(path) || path[0] != '/' || path[^1] == '/')
        {
          failures.Add($"{nameof(MetronomeOptions.ExcludePaths)} entry '{path}' must start with '/' and must not end with '/'.");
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
