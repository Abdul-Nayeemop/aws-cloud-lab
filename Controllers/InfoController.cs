using Microsoft.AspNetCore.Mvc;

namespace CloudLabApi.Controllers;

[ApiController]
[Route("api/info")]
public class InfoController : ControllerBase
{
    private readonly IWebHostEnvironment _env;

    public InfoController(IWebHostEnvironment env) => _env = env;

    [HttpGet]
    public IActionResult Get() => Ok(new
    {
        server = Environment.MachineName,
        time = DateTime.UtcNow,
        environment = _env.EnvironmentName
    });
}