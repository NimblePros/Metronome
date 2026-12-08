# Issue #21: Track Dapper and ADO.NET calls without passing DbCallCounter

https://github.com/NimblePros/Metronome/issues/21

## Summary

The Dapper wrappers from #13 need `DbCallCounter` as the first argument of every call, and multi-mapping
queries, `QueryMultiple` and plain ADO.NET aren't tracked. Add a wrapping `DbConnection` (option 1 in the
issue, the MiniProfiler approach) that times every command it creates, so any Dapper or ADO.NET call made
through it is counted on the current request's `DbCallCounter` with no change to call sites.

## Assumptions

- The issue is labelled `discussion` and offers two options. Option 1 (wrapping connection) is chosen: it
  works with every ADO.NET provider, while diagnostics events (option 2) vary by provider.
- The counter is found through `IHttpContextAccessor`, like `DbCallCountingInterceptor`. Commands run outside
  a request aren't counted. Failed commands aren't counted, matching EF Core and HTTP tracking.
- Timing matches EF Core's interceptor: a reader call is timed until `ExecuteReader` returns, not until all
  rows are read. (The existing Dapper wrappers time buffered reads too; that difference is documented.)
- The existing `DbCallCounter` overloads stay for compatibility, so the Dapper dependency stays for now. The
  package split is #9.
- Using a wrapped connection together with the counter overloads counts a call twice; documented.

## Phase 1: Wrapping connection

- [x] `MetronomeDbConnection : DbConnection` wraps an inner `DbConnection`, forwards members (connection
      string, state, open/close sync+async, `StateChange`, `ChangeDatabase`, `GetSchema`, dispose), and
      exposes `InnerConnection`.
- [x] `MetronomeDbCommand : DbCommand` wraps the inner command; times `ExecuteNonQuery`, `ExecuteScalar`,
      `ExecuteReader` (sync and async) and records successful calls. Unwraps the connection/transaction set on it.
- [x] `MetronomeDbTransaction : DbTransaction` wraps the inner transaction so `Transaction.Connection` is
      the wrapper and commands can be given the wrapped transaction.
- [x] `WithMetronome()` extension on `DbConnection` (with optional `IHttpContextAccessor`).
- [x] XML docs.

## Phase 2: Automated tests (`tests/NimblePros.Metronome.Tests`)

- [x] Unit tests (SQLite in-memory, `HttpContextAccessor` set to a context with a `DbCallCounter`):
      ADO.NET `ExecuteNonQuery`/`ExecuteScalar`/`ExecuteReader` sync and async are counted; Dapper
      `Query`, multi-mapping `Query`, `QueryMultiple`, `Execute` counted without a counter argument;
      transactions work (commit/rollback, `Transaction.Connection` is the wrapper); failed commands aren't
      counted; no request → not counted and no error; state/open/close/dispose forwarded.
- [x] Integration test via TestServer: endpoint using a wrapped connection reports its calls in the header
      and sequential requests don't accumulate.

## Phase 3: Docs and sample

- [x] README: new "Dapper and ADO.NET tracking" section; keep the counter-argument overloads as an alternative.
- [x] Release note line in the csproj.
- [x] Sample `/dapper` endpoint uses `WithMetronome()`.

## Phase 4: Independent review

- [ ] Separate review agent (fresh context) reviews the full diff.
- [ ] Address all significant findings (or record why not, below).

## Phase 5: Final verification

- [ ] Run `dotnet build && dotnet test && dotnet format --verify-no-changes`; all clean.

## Review notes
