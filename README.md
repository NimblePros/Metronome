# Metronome by NimblePros

[![Build and Test](https://github.com/NimblePros/Metronome/actions/workflows/ci.yml/badge.svg)](https://github.com/NimblePros/Metronome/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/NimblePros.Metronome.svg)](https://www.nuget.org/packages/NimblePros.Metronome)

A simple tool for tracking Database and Http calls per ASP.NET Core request.

Supports .NET 10 and .NET 11.

## Installation

Install the NuGet package:

```powershell
Install-Package NimblePros.Metronome

dotnet add package NimblePros.Metronome
```

## Usage

Refer to the sample in the [sample](sample) directory.

### Wire up services

```csharp
builder.Services.AddMetronome();
```

### Add Middleware

Add the middleware near the top of the pipeline. Recommended to be used only in development environment.

```csharp
if (app.Environment.IsDevelopment())
{
  app.UseMetronomeLoggingMiddleware();
}
```

`UseMetronomeLoggingMiddleware` logs database and HTTP calls together in a single log statement, and adds the [response header](#http-headers). To log only one kind of call, use one or both of the separate middleware instead. They log, but don't add the header.

```csharp
app.UseMetronomeDbLoggingMiddleware();   // database calls only
app.UseMetronomeHttpLoggingMiddleware(); // HTTP calls only
```

### Options

By default, each request's summary is logged at `Information`, requests with no calls aren't logged, and `UseMetronomeLoggingMiddleware` adds the [response header](#http-headers). To change this, set `MetronomeOptions` in code:

```csharp
builder.Services.AddMetronome(options =>
{
  options.LogLevel = LogLevel.Debug;
  options.DbCallCountWarningThreshold = 10;
  options.ExcludePaths = ["/health", "/metrics"];
  options.ShouldTrackRequest = context => !context.Request.Headers.ContainsKey("X-Synthetic-Check");
});
```

Or bind them from configuration, such as `appsettings.json`. Pass the `Metronome` section, not the whole configuration. Changes to a source that reloads apply to later requests without a restart.

```csharp
builder.Services.AddMetronome(builder.Configuration.GetSection("Metronome"));
```

```json
{
  "Metronome": {
    "Enabled": true,
    "LogLevel": "Information",
    "LogRequestsWithNoCalls": false,
    "DbCallCountWarningThreshold": 10,
    "DbDurationWarningThreshold": "00:00:00.500",
    "HttpCallCountWarningThreshold": 5,
    "HttpDurationWarningThreshold": "00:00:02",
    "AddResponseHeader": true,
    "ResponseHeaderName": "NimblePros.Metronome",
    "ExcludePaths": [ "/health", "/metrics" ]
  }
}
```

| Option | Default | Description |
|---|---|---|
| `Enabled` | `true` | Turns Metronome on or off. When `false`, requests pass straight through the middleware with no log or header, and database and HTTP calls aren't counted. |
| `LogLevel` | `Information` | Level of each request's summary. `None` turns the summary off. |
| `LogRequestsWithNoCalls` | `false` | Also log requests that make no calls, to confirm Metronome is wired up. |
| `DbCallCountWarningThreshold` | none | Log the summary at `Warning` when a request makes more database calls than this. |
| `DbDurationWarningThreshold` | none | Log the summary at `Warning` when a request's database calls take longer than this in total. |
| `HttpCallCountWarningThreshold` | none | Log the summary at `Warning` when a request makes more HTTP calls than this. |
| `HttpDurationWarningThreshold` | none | Log the summary at `Warning` when a request's HTTP calls take longer than this in total. |
| `AddResponseHeader` | `true` | Whether `UseMetronomeLoggingMiddleware` adds the response header. |
| `ResponseHeaderName` | `NimblePros.Metronome` | Name of the response header. It can't be a standard header, such as `Content-Type`. |
| `ExcludePaths` | none | Path prefixes of requests that aren't logged or given the header. Each starts with `/`, doesn't end with `/`, and matches whole segments, ignoring case: `/health` matches `/health/ready` but not `/healthz`. |
| `ShouldTrackRequest` | none | Code only. Return `false` for requests that shouldn't be logged or given the header. |

The thresholds help the slow or chatty requests (such as N+1 queries) stand out. A summary over a threshold is logged at `Warning`, or at `LogLevel` if that's higher. The separate DB and HTTP middleware only check their own kind of threshold. Durations in configuration use the `TimeSpan` format, `hh:mm:ss.fff`: `"00:00:00.500"` is half a second, while `"500"` would be 500 days.

Set `Enabled` to `false` in a configuration source that reloads to switch Metronome off (or back on) without a restart, for example to rule it out while chasing a problem in production.

Invalid options, such as a threshold of 0 or a path that doesn't start with `/`, stop the app at startup. If a configuration reload makes them invalid later, Metronome logs a warning and keeps using the last valid options.

### EF Core Query Tracking

```csharp
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString) // or any other provider
        .AddMetronomeDbTracking()
    );
```

`AddDbContextPool`, `AddDbContextFactory`, and `AddPooledDbContextFactory` work the same way, and calls are still counted per request:

```csharp
builder.Services.AddDbContextPool<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString).AddMetronomeDbTracking());

builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString).AddMetronomeDbTracking());
```

The service provider argument is no longer needed, but the `AddMetronomeDbTracking(provider)` overload, used with `(provider, options) => ...`, still works.

Only calls made during a request are counted. Calls made elsewhere, such as from a hosted service, run as usual without being counted.

### Dapper and ADO.NET Tracking

Wrap the connection once, where you create it, with `WithMetronome()`. Every command run through the wrapped connection is counted with any EF Core calls in the same request, whether it comes from Dapper (including multi-mapping queries and `QueryMultiple`) or from plain ADO.NET. Call sites don't change.

```csharp
using NimblePros.Metronome;

builder.Services.AddScoped<DbConnection>(_ => new SqlConnection(connectionString).WithMetronome());

public class OrdersService(DbConnection connection)
{
  public Task<IEnumerable<Order>> ListAsync(int customerId) =>
    connection.QueryAsync<Order>("SELECT * FROM Orders WHERE CustomerId = @customerId", new { customerId });
}
```

As with EF Core tracking, only commands that succeed during a request are counted, and a reader is timed until it is returned, not until all its rows are read. `QueryMultiple` counts as one call. Transactions started on the wrapped connection can be passed to its commands as usual. For provider-specific APIs that need the provider's own connection type, such as `SqlBulkCopy`, use `InnerConnection`; commands run directly on it aren't counted.

#### Using Dapper alongside EF Core

Every call is counted once however the two are combined, so you can choose whichever setup suits your app.

**Separate connections (simplest).** Give EF Core the connection string, so it opens its own connection, tracked by `AddMetronomeDbTracking`. Register a wrapped connection for Dapper:

```csharp
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(connectionString).AddMetronomeDbTracking());

builder.Services.AddScoped<DbConnection>(_ => new SqlConnection(connectionString).WithMetronome());
```

**Dapper on the DbContext's connection.** To run Dapper on the same connection as EF Core, for example to share a transaction, wrap `GetDbConnection()` with `ownsConnection: false`. That way, disposing the wrapper doesn't dispose the connection EF Core is still using. Pass EF Core's transaction to Dapper as usual:

```csharp
await using var transaction = await db.Database.BeginTransactionAsync();
var connection = db.Database.GetDbConnection().WithMetronome(ownsConnection: false);

await connection.ExecuteAsync(sql, param, transaction: transaction.GetDbTransaction());
```

**EF Core on a wrapped connection.** If you give EF Core a wrapped connection (`options.UseSqlServer(wrappedConnection)`), the wrapper counts its calls, and `AddMetronomeDbTracking` skips them, so they aren't counted twice. You don't need `AddMetronomeDbTracking` in this case, but it does no harm.

Code that checks the connection's type sees `MetronomeDbConnection` instead of the provider's connection, which has some limits:

- Dapper only sends arrays as native array parameters to connections it recognizes by type name, such as `NpgsqlConnection`. On a wrapped Npgsql connection it expands an array into a list, so a query like `WHERE id = ANY(@ids)` fails. Use `IN @ids`, or the [counter argument](#passing-the-counter-alternative) for those queries.
- `CreateBatch()` isn't supported, so `DbBatch` calls aren't available or counted.
- Commands made through the provider's `DbProviderFactory`, or on `InnerConnection`, aren't counted.

Oracle's `BindByName`, `FetchSize`, and `InitialLONGFetchSize` command settings, which Dapper sets, are passed through to the provider's command.

#### Passing the counter (alternative)

Instead of wrapping the connection, you can inject the scoped `DbCallCounter` and pass it as the first argument of a Dapper call. On a wrapped connection, the wrapper counts the call instead, so it isn't counted twice.

```csharp
public class OrdersService(IDbConnection connection, DbCallCounter counter)
{
  public Task<IEnumerable<Order>> ListAsync(int customerId) =>
    connection.QueryAsync<Order>(counter, "SELECT * FROM Orders WHERE CustomerId = @customerId", new { customerId });
}
```

Available with sync and async versions: `Query<T>`, `QueryFirst<T>`, `QueryFirstOrDefault<T>`, `QuerySingle<T>`, `QuerySingleOrDefault<T>`, `Execute`, and `ExecuteScalar<T>`. Other Dapper methods, such as multi-mapping queries and `QueryMultiple`, are not tracked this way. These wrappers time a query until its rows are read.

### HttpClient Tracking

Only calls made during a request are tracked. Calls made elsewhere, such as from a hosted service, are sent as usual without being counted.

```csharp
// simple named client
builder.Services.AddHttpClient("Foo")
    .AddMetronomeHandler();

// strongly typed client
builder.Services.AddScoped<IPostsService, PostsService>(); // interface is optional
builder.Services.AddHttpClient<IPostsService, PostsService>()
    .ConfigureHttpClient(client =>
    {
      client.BaseAddress = new Uri("https://my-json-server.typicode.com/typicode/demo/");
    })
    .AddMetronomeHandler();
```

The default client, from `IHttpClientFactory.CreateClient()` or `builder.Services.AddHttpClient()`, has the name `Options.DefaultName` (from `Microsoft.Extensions.Options`). To track it, add the handler to that name:

```csharp
builder.Services.AddHttpClient(Options.DefaultName)
    .AddMetronomeHandler();
```

To track every client from `IHttpClientFactory`, including the default client, all named and typed clients, and clients registered by other libraries, use `AddMetronomeHandlerToAllHttpClients`. A client that also calls `AddMetronomeHandler` still counts each call once. Because this handler runs before each client's own handlers, a client with a retry handler (such as `AddStandardResilienceHandler`) counts all the attempts as one call. To count each attempt, add `AddMetronomeHandler` to that client after its retry handler, and don't use `AddMetronomeHandlerToAllHttpClients`.

```csharp
builder.Services.AddMetronomeHandlerToAllHttpClients();
```

## Expected Output

### Log Output

When hitting individual pages or endpoints, you should see the following output in the console:

```
info: NimblePros.Metronome.CombinedCallLoggingMiddleware[0]
      Database calls: 2, Database time: 6.4678 ms, HTTP calls: 1, HTTP time: 222.3137 ms
```

Nothing is logged for a request that makes no calls. With the separate middleware, each logs its own line:

```
info: NimblePros.Metronome.DbCallLoggingMiddleware[0]
      Database calls: 2, Total time: 6.4678 ms
info: NimblePros.Metronome.HttpCallLoggingMiddleware[0]
      HTTP calls: 1, Total time: 222.3137 ms
```

### HTTP Headers

In addition, the information is added to a `NimblePros.Metronome` response header:

```
NimblePros.Metronome: DbCallCount=2;DbCallDuration=6.4678ms;HttpCallCount=1;HttpCallDuration=222.3137ms
```

## Using the Information

You can use this to identify slow pages or endpoints and optimize them by adding caching, combining queries, or reducing the number of HTTP calls.

If you need help doing this in an effective way across your entire application, [contact NimblePros](https://nimblepros.com). We do this all the time.
