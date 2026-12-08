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

- [x] Separate review agent (fresh context) reviews the full diff.
- [x] Address all significant findings (or record why not, below).

## Phase 5: Final verification

- [x] Run `dotnet build && dotnet test && dotnet format --verify-no-changes`; all clean.

## Review notes

Independent review found no correctness bugs for SQLite/SQL Server; findings and outcomes:

1. Dapper only sends native array parameters to connections named like `NpgsqlConnection`/`ClickHouseConnection`,
   so a wrapped Npgsql connection expands arrays (`ANY(@ids)` fails). **Not fixable here** (Dapper has no hook);
   documented in the README and XML docs, with `IN @ids` or the counter overloads as workarounds.
2. Dapper sets Oracle's `BindByName`/`FetchSize`/`InitialLONGFetchSize` only when the command type has them.
   **Fixed:** `MetronomeDbCommand` exposes them and forwards to the inner command via cached reflection; tested.
3. `MetronomeDbTransaction` had no `DisposeAsync` (sync rollback on async path). **Fixed**, tested.
4. `MetronomeDbCommand` had no `DisposeAsync`. **Fixed**, tested.
5. Wrapper missed the `Closed` `StateChange` raised while disposing. **Fixed** (unsubscribe after dispose), tested.
6. Batching and `DbProviderFactory` not documented. **Fixed:** `DbProviderFactory` now returns the inner
   provider's factory (tested); batching documented as unsupported.
7. `Stopwatch.StartNew()` allocation per command. **Fixed:** `Stopwatch.GetTimestamp()`.
8. `Transaction` getter could return a stale wrapper. **Fixed**, tested.
9. `WithMetronome(accessor)` on an already wrapped connection keeps the original accessor. **Documented.**

`dotnet format --verify-no-changes` already fails on `main` for unrelated sample files (Migrations, Pages);
those are left unchanged in this PR to keep it scoped. Formatting is verified clean for the files changed here.

## Follow-up: EF Core and Dapper together (PR feedback)

The README only warned that a wrapped connection given to EF Core double counts, with no setup guidance, and
wrapping `dbContext.Database.GetDbConnection()` would dispose EF Core's connection along with the wrapper.

- [x] `DbCallCountingInterceptor` skips commands that are `MetronomeDbCommand`, so EF Core on a wrapped
      connection counts each call once.
- [x] `DapperExtensions` counter overloads don't record on a wrapped connection, so they never double count.
- [x] `ownsConnection` parameter (default true) on `MetronomeDbConnection` / `WithMetronome()`; false leaves
      the inner connection undisposed.
- [x] Tests (`EfCoreAndDapperTests`): EF Core on a wrapped connection, Dapper on the context's connection with
      `ownsConnection: false`, Dapper joining EF's transaction, counter overload on a wrapped connection.
      Mutation-checked: disabling the interceptor skip fails the EF test (8 vs 6).
- [x] README "Using Dapper alongside EF Core" section with the three setups; release note.
- [x] Verify: build, 89/89 tests on net10.0 and net11.0, format clean outside the pre-existing sample files.

