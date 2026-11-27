var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", () => "CloudLabApi is running on AWS!");

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

app.MapGet("/api/info", () => new
{
    server = Environment.MachineName,
    time = DateTime.UtcNow,
    environment = app.Environment.EnvironmentName
});

app.Run();