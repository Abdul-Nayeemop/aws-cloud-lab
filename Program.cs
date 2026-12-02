using CloudLabApi.Repositories;
using CloudLabApi.Services;
using Npgsql;
using CloudLabApi.Configuration;

var builder = WebApplication.CreateBuilder(args);

// Connection string comes from configuration/environment, never hardcoded.
var connString = await ConnectionStringResolver.ResolveAsync(builder.Configuration);

builder.Services.AddSingleton(NpgsqlDataSource.Create(connString));
builder.Services.AddScoped<IVisitRepository, VisitRepository>();
builder.Services.AddScoped<IVisitService, VisitService>();
builder.Services.AddControllers();

var app = builder.Build();

app.MapGet("/", () => "CloudLabApi is running on AWS!");
app.MapControllers();

app.Run();