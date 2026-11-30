using CloudLabApi.Models;

namespace CloudLabApi.Services;

public interface IVisitService
{
    Task<VisitSummary> RecordVisitAsync(CancellationToken ct = default);
}