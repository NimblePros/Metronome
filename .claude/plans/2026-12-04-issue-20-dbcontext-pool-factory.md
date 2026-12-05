# Issue #20: Support AddDbContextPool and AddDbContextFactory

https://github.com/NimblePros/Metronome/issues/20

## Summary

`DbCallCountingInterceptor` currently takes the scoped `DbCallCounter` in its constructor, so it only
works when the DbContext options are built in the request scope (`AddDbContext((provider, options) => ...)`).
Pooled and factory registrations build options once, which either fails scope validation or shares one
counter across every request.

Fix: resolve the counter per command through `IHttpContextAccessor`, like `HttpCallCountingHandler`.

## Assumptions

- Replacing the interceptor's public constructor (`DbCallCounter` → `IHttpContextAccessor`) is acceptable
  for a 0.x package. Keeping both constructors would make DI constructor selection ambiguous. Users who
  only call `AddMetronomeDbTracking` are unaffected.
- The new parameterless `AddMetronomeDbTracking()` overload uses a shared interceptor instance built on
  `new HttpContextAccessor()`. `HttpContextAccessor` reads a static `AsyncLocal`, so any instance sees the
  current request as long as `IHttpContextAccessor` is registered (which `AddMetronome()` does).
- Commands executed outside a request (startup, hosted services) are not counted, matching the HTTP handler.

## Phase 1: Interceptor and registration

- [x] Change `DbCallCountingInterceptor` to take `IHttpContextAccessor` and resolve
      `HttpContext?.RequestServices.GetService<DbCallCounter>()` on each executed command; skip when null.
- [x] Register the interceptor as a singleton in `AddMetronome()`.
- [x] Add `AddMetronomeDbTracking(this DbContextOptionsBuilder)` overload with no provider; keep the
      `(provider)` overload for compatibility.
- [x] Update XML docs.

## Phase 2: Automated tests (`tests/NimblePros.Metronome.Tests`)

New integration test class `DbContextRegistrationTests` (TestServer + SQLite in-memory, scope validation on):

- [x] Theory over registrations: `AddDbContext` (with and without provider), `AddDbContextPool`,
      `AddDbContextFactory`, `AddPooledDbContextFactory` — each request reports exactly its own
      DB call count in the header, and sequential requests don't accumulate.
- [x] Concurrent requests against pooled and factory contexts each report only their own calls.
- [x] A context used outside a request runs its commands without error and without counting.
- [x] Existing tests keep passing.

## Phase 3: Docs and sample

- [x] Remove the README note saying pool/factory aren't supported; document the new overload and examples.
- [x] Add release note line in the csproj.
- [x] Switch the sample to the parameterless overload.

## Phase 4: Independent review

- [ ] Separate review agent (fresh context) reviews the full diff for correctness, missed requirements,
      test gaps, security, performance, and accessibility.
- [ ] Address all significant findings (or record why not, below).

## Phase 5: Final verification

- [ ] Run `dotnet build && dotnet test && dotnet format --verify-no-changes`; all clean.

## Review notes

(filled in after review)
