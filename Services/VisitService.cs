using CloudLabApi.Models;
using CloudLabApi.Repositories;

namespace CloudLabApi.Services;

public class VisitService : IVisitService
{
    private readonly IVisitRepository _repository;

    public VisitService(IVisitRepository repository) => _repository = repository;

    public async Task<VisitSummary> RecordVisitAsync(CancellationToken ct = default)
    {
        var server = Environment.MachineName;
        var total = await _repository.AddVisitAndGetCountAsync(server, ct);
        return new VisitSummary(total, server, DateTime.UtcNow);
    }
}