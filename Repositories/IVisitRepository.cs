namespace CloudLabApi.Repositories;

public interface IVisitRepository
{
    Task<long> AddVisitAndGetCountAsync(string server, CancellationToken ct = default);
}