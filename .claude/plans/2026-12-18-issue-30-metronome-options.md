# Issue #30: Add MetronomeOptions with logging, threshold, header, and request filtering options

https://github.com/NimblePros/Metronome/issues/30

Parent: #5 (Configuration Settings). Sibling sub-issues: #31 (`Enabled`), #32 (`LogCallDetails`), both blocked by this one.

## Summary

Add a `MetronomeOptions` class, settable in code or bound from configuration, with the options that only
affect the three logging middleware: log level, logging requests with no calls, warning thresholds, the
response header, and request filtering.

## Assumptions

- Defaults reproduce today's behavior exactly, so `AddMetronome()` is unchanged for existing apps.
- The middleware reads options through `IOptionsMonitor<MetronomeOptions>.CurrentValue` (taken as an
  `InvokeAsync` parameter, like the counters and logger), so reloaded configuration applies to the next
  request. #31 builds on this for `Enabled`.
- A threshold breach logs at `Warning`, or at `LogLevel` if that is higher (`Error`, `Critical`).
  `LogLevel.None` turns the summary line off, even for breaches.
- A threshold counts as breached when the value is greater than the threshold (`> 10` calls).
- The separate DB and HTTP middleware only check their own kind's thresholds. The combined middleware checks all four.
- `ExcludePaths` entries are path prefixes matched by segment and case-insensitively (`PathString.StartsWithSegments`),
  so `/health` excludes `/health` and `/health/ready` but not `/healthz`. Entries must start with `/`.
- Excluded requests are still counted (counting is per request and cheap), just not logged or given the header.
- Validation: count thresholds must be > 0, duration thresholds > zero, the header name must be a valid HTTP token,
  and `ExcludePaths` entries must be non-empty and start with `/`. Validated on start (`ValidateOnStart`).
- The header options only apply to `UseMetronomeLoggingMiddleware`; the separate middleware still don't add a header.
- Log message templates are unchanged.

## Phase 1: Options and registration

- [x] `MetronomeOptions` with `LogLevel`, `LogRequestsWithNoCalls`, four thresholds, `AddResponseHeader`,
      `ResponseHeaderName`, `ExcludePaths`, `ShouldTrackRequest`, with XML docs.
- [x] Internal helpers on the options: `ShouldTrack(HttpContext)` and the level to log at.
- [x] `MetronomeOptionsValidator : IValidateOptions<MetronomeOptions>`.
- [x] `AddMetronome()` registers options + validator + `ValidateOnStart`; add `AddMetronome(Action<MetronomeOptions>)`
      and `AddMetronome(IConfiguration)` overloads.

## Phase 2: Middleware

- [x] `CombinedCallLoggingMiddleware`: filtering, level, no-call logging, thresholds, header on/off and name.
- [x] `DbCallLoggingMiddleware` and `HttpCallLoggingMiddleware`: filtering, level, no-call logging, own thresholds.

## Phase 3: Automated tests (`tests/NimblePros.Metronome.Tests/MetronomeOptionsTests.cs`)

Integration tests with `TestServer` and `FakeLogCollector`, as in `MiddlewareAndHttpClientTests`:

- [x] Defaults match today's behavior (existing tests stay unchanged and pass).
- [x] `LogLevel` changes the summary level for all three middleware; `None` logs nothing.
- [x] `LogRequestsWithNoCalls` logs requests without calls.
- [x] Each threshold escalates to `Warning` when exceeded and not when not exceeded; separate middleware ignore the other kind's thresholds; `LogLevel` above `Warning` is kept.
- [x] `AddResponseHeader = false` drops the header but still logs; `ResponseHeaderName` renames it.
- [x] `ExcludePaths` skips log and header, matches by segment and ignores case; `ShouldTrackRequest` skips requests too.
- [x] Binding from configuration (including an array and a `TimeSpan`).
- [x] Invalid options fail at startup with `OptionsValidationException`.

## Phase 4: Docs and sample

- [x] README "Options" section with `Program.cs` and `appsettings.json` examples.
- [x] Sample app: bind from an `appsettings.json` `Metronome` section.
- [x] Package release notes.

## Phase 5: Independent review

- [ ] Separate agent with fresh context reviews the full diff against #30 for correctness, missed requirements,
      test gaps, regressions, security, and performance.
- [ ] Address all significant findings, recording any deliberately skipped below.

## Phase 6: Verification

- [ ] `dotnet build && dotnet test && dotnet format --verify-no-changes` passes after the last change.
