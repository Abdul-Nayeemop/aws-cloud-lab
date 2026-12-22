using Microsoft.AspNetCore.Mvc;

namespace CloudLabApi.Controllers;

[ApiController]
[Route("version")]
public class VersionController : ControllerBase
{
    [HttpGet]
        public IActionResult Get() => Ok(new { version = Environment.GetEnvironmentVariable("APP_VERSION") ?? "local" });
}