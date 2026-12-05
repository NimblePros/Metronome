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

### Dapper Query Tracking

Inject the scoped `DbCallCounter` and pass it as the first argument of a Dapper call. Calls are counted with any EF Core calls in the same request.

```csharp
using NimblePros.Metronome;

public class OrdersService(IDbConnection connection, DbCallCounter counter)
{
  public Task<IEnumerable<Order>> ListAsync(int customerId) =>
    connection.QueryAsync<Order>(counter, "SELECT * FROM Orders WHERE CustomerId = @customerId", new { customerId });
}
```

Available with sync and async versions: `Query<T>`, `QueryFirst<T>`, `QueryFirstOrDefault<T>`, `QuerySingle<T>`, `QuerySingleOrDefault<T>`, `Execute`, and `ExecuteScalar<T>`. Other Dapper methods, such as multi-mapping queries and `QueryMultiple`, are not tracked.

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
