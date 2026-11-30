using Npgsql;

namespace CloudLabApi.Repositories;

public class VisitRepository : IVisitRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public VisitRepository(NpgsqlDataSource dataSource) => _dataSource = dataSource;

    public async Task<long> AddVisitAndGetCountAsync(string server, CancellationToken ct = default)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);

        await using (var create = new NpgsqlCommand(
            "CREATE TABLE IF NOT EXISTS api_visits (id SERIAL PRIMARY KEY, server TEXT, visited_at TIMESTAMP DEFAULT NOW())", conn))
        {
            await create.ExecuteNonQueryAsync(ct);
        }

        await using (var insert = new NpgsqlCommand(
            "INSERT INTO api_visits (server) VALUES (@server)", conn))
        {
            insert.Parameters.AddWithValue("server", server);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await using var count = new NpgsqlCommand("SELECT COUNT(*) FROM api_visits", conn);
        return (long)(await count.ExecuteScalarAsync(ct))!;
    }
}