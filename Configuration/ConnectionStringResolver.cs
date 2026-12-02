using System.Text.Json;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Npgsql;

namespace CloudLabApi.Configuration;

public static class ConnectionStringResolver
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static async Task<string> ResolveAsync(IConfiguration config)
    {
        var secretId = config["Database:SecretId"];

        // Local development: no secret configured, use the normal connection string.
        if (string.IsNullOrWhiteSpace(secretId))
        {
            return config.GetConnectionString("Default")
                ?? throw new InvalidOperationException(
                    "Set Database:SecretId (on AWS) or ConnectionStrings:Default (locally).");
        }

        // On AWS: read the secret using the EC2 instance's IAM role credentials.
        using var client = new AmazonSecretsManagerClient();
        var response = await client.GetSecretValueAsync(new GetSecretValueRequest { SecretId = secretId });

        var secret = JsonSerializer.Deserialize<RdsSecret>(response.SecretString, JsonOptions)
            ?? throw new InvalidOperationException($"Secret '{secretId}' is empty or invalid.");

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = secret.Host,
            Port = secret.Port,
            Username = secret.Username,
            Password = secret.Password,
            Database = config["Database:Name"] ?? "cloudlab",
            SslMode = SslMode.Require
        };

        return builder.ConnectionString;
    }

    // Matches the JSON format of an "RDS database credentials" secret.
    private sealed record RdsSecret(string Username, string Password, string Host, int Port);
}