# Issue #30: Add MetronomeOptions with logging, threshold, header, and request filtering options

https://github.com/NimblePros/Metronome/issues/30

Parent: #5 (Configuration Settings). Sibling sub-issues: #31 (`Enabled`), #32 (`LogCallDetails`), both blocked by this one.

## Summary

Add a `MetronomeOptions` class, settable in code or bound from configuration, with the options that only
affect the three logging middleware: log level, logging requests with no calls, warning thresholds, the
response header, and request filtering.

## Assumptions

- Defaults reproduce today's behavior exactly, so `AddMetronome()` is unchanged for existing apps.
- The middleware reads options through an internal `MetronomeOptionsSource` (wrapping `IOptionsMonitor`) resolved
  from the request's services, so reloaded configuration applies to the next request and the public `InvokeAsync`
  signatures don't change. #31 builds on this for `Enabled`.
- A threshold breach logs at `Warning`, or at `LogLevel` if that is higher (`Error`, `Critical`).
  `LogLevel.None` turns the summary line off, even for breaches.
- A threshold counts as breached when the value is greater than the threshold (`> 10` calls).
- The separate DB and HTTP middleware only check their own kind's thresholds. The combined middleware checks all four.
- `ExcludePaths` entries are path prefixes matched by segment and case-insensitively (`PathString.StartsWithSegments`),
  so `/health` excludes `/health` and `/health/ready` but not `/healthz`. Entries must start with `/`.
- Excluded requests are still counted (counting is per request and cheap), just not logged or given the header.
- Validation: count thresholds must be > 0, duration thresholds > zero, the header name must be a valid HTTP token
  and not a standard header, and `ExcludePaths` entries must start with `/` and not end with `/`. Validated at startup
  by a hosted service (not `ValidateOnStart`; see review notes).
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

- [x] Separate agent with fresh context reviews the full diff against #30 for correctness, missed requirements,
      test gaps, regressions, security, and performance.
- [x] Address all significant findings, recording any deliberately skipped below.

### Review findings

- Fixed: an invalid value from a configuration reload made every request throw. Validation moved out of the options
  pipeline (a registered `IValidateOptions` also runs inside the reload callback, throwing on the reload thread) into a
  startup hosted service plus `MetronomeOptionsSource`, which keeps the last valid options and logs one warning.
- Fixed: the separate middleware evaluated `ShouldTrack` after `_next`; now before, like the combined middleware.
- Fixed: `ResponseHeaderName` could overwrite standard headers; the validator rejects names in `HeaderNames`.
- Fixed: test gaps (HTTP middleware exclusion, `LogRequestsWithNoCalls` on excluded paths, header on excluded path,
  invalid configuration at startup, reload, calling `AddMetronome` twice).
- Fixed: `ExcludePaths` entries ending in `/` (including `/`) are rejected; README notes the `TimeSpan` format and that
  a section, not the root, is passed.
- Fixed by the above: `InvokeAsync` signatures no longer change.
- Not changed: a reloaded value the binder can't convert (for example `"LogLevel": "Loud"`) throws inside
  `IOptionsMonitor`'s own reload callback. That is standard .NET options behavior for every bound options type and
  can't be handled here; `MetronomeOptionsSource` still falls back to the last valid options for later requests.
- Not changed: `MetronomeOptions` stays unsealed with a `string[]` `ExcludePaths`, which is the conventional shape for
  bindable options classes.

## Phase 6: Verification

- [x] `dotnet build && dotnet test && dotnet format --verify-no-changes` passes after the last change (format checked on
      the library and test projects; the sample project has formatting issues on `main` that #22 covers, and CI doesn't run format).
