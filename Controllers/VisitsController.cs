using CloudLabApi.Services;
using Microsoft.AspNetCore.Mvc;

namespace CloudLabApi.Controllers;

[ApiController]
[Route("api/visits")]
public class VisitsController : ControllerBase
{
    private readonly IVisitService _visitService;
    private readonly ILogger<VisitsController> _logger;

    public VisitsController(IVisitService visitService, ILogger<VisitsController> logger)
    {
        _visitService = visitService;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        try
        {
            return Ok(await _visitService.RecordVisitAsync(ct));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to record visit");
            return Problem("Could not reach the database.", statusCode: 503);
        }
    }
}