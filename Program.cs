using CloudLabApi.Repositories;
using CloudLabApi.Services;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

// Connection string comes from configuration/environment, never hardcoded.
var connString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");

builder.Services.AddSingleton(NpgsqlDataSource.Create(connString));
builder.Services.AddScoped<IVisitRepository, VisitRepository>();
builder.Services.AddScoped<IVisitService, VisitService>();
builder.Services.AddControllers();

var app = builder.Build();

app.MapGet("/", () => "CloudLabApi is running on AWS!");
app.MapControllers();

app.Run();