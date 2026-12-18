using MetricTesting2.Data;
using Dapper;
using MetricTesting2.Pages;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NimblePros.Metronome;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
var connectionString = builder.Configuration.GetConnectionString("SqliteConnection") ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
// AddDbContextPool and AddDbContextFactory work with AddMetronomeDbTracking too.
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString)
    .AddMetronomeDbTracking()
    );
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddDefaultIdentity<IdentityUser>(options => options.SignIn.RequireConfirmedAccount = true)
    .AddEntityFrameworkStores<ApplicationDbContext>();
builder.Services.AddRazorPages();

// Options are read from the "Metronome" section of appsettings.json.
builder.Services.AddMetronome(builder.Configuration.GetSection(MetronomeOptions.SectionName));

builder.Services.AddScoped<IPostsService, PostsService>();
builder.Services.AddHttpClient<IPostsService, PostsService>()
    .ConfigureHttpClient(client =>
    {
      client.BaseAddress = new Uri("https://my-json-server.typicode.com/typicode/demo/");
    })
    .AddMetronomeHandler();

// the default client, from IHttpClientFactory.CreateClient()
// (or call builder.Services.AddMetronomeHandlerToAllHttpClients() to track every client)
builder.Services.AddHttpClient(Options.DefaultName)
    .AddMetronomeHandler();

builder.Services.AddHttpClient("Foo")
    .AddMetronomeHandler();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
  app.UseMigrationsEndPoint();
  app.UseMetronomeLoggingMiddleware();
}
else
{
  app.UseExceptionHandler("/Error");
  // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
  app.UseHsts();
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.MapGet("/hello", async (IHttpClientFactory factory) =>
{
  var client = factory.CreateClient("Foo");
  client.BaseAddress = new Uri("https://my-json-server.typicode.com/typicode/demo/");
  await client.GetAsync("posts");
  return Results.Text("Hello World");
});

app.MapGet("/default-client", async (IHttpClientFactory factory) =>
{
  var client = factory.CreateClient();
  await client.GetAsync("https://my-json-server.typicode.com/typicode/demo/posts");
  return Results.Text("Called the default client");
});

// Every Dapper or ADO.NET call through a connection wrapped with WithMetronome() is counted.
app.MapGet("/dapper", async () =>
{
  await using var connection = new SqliteConnection(connectionString).WithMetronome();
  var roleCount = await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM AspNetRoles");
  return Results.Text($"Role count: {roleCount}");
});


app.Run();

