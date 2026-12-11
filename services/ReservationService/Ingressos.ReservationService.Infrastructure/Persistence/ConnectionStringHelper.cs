using Npgsql;

namespace Ingressos.ReservationService.Infrastructure.Persistence;

/// <summary>
/// Converte URIs gerenciadas do Railway (postgres://... e redis://...) para connection strings nativas do .NET.
/// Mantem pool equilibrado (MaxPoolSize=35) para 3 microsservicos compartilharem o mesmo Postgres sem erro 53300.
/// </summary>
public static class ConnectionStringHelper
{
    public static string NormalizePostgres(string rawConnectionString, string schema = "reservation_schema")
    {
        if (string.IsNullOrWhiteSpace(rawConnectionString))
            throw new InvalidOperationException("String de conexao PostgreSQL nao configurada.");

        NpgsqlConnectionStringBuilder builder;

        if (rawConnectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            rawConnectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(rawConnectionString);
            var userInfo = uri.UserInfo.Split(':', 2);
            builder = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 5432,
                Username = Uri.UnescapeDataString(userInfo[0]),
                Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
                Database = uri.AbsolutePath.TrimStart('/')
            };

            if (!string.IsNullOrEmpty(uri.Query))
            {
                var queryParts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in queryParts)
                {
                    var kv = part.Split('=', 2);
                    if (kv.Length == 2 && kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase) &&
                        Enum.TryParse<SslMode>(kv[1], true, out var sslMode))
                    {
                        builder.SslMode = sslMode;
                    }
                }
            }
        }
        else
        {
            builder = new NpgsqlConnectionStringBuilder(rawConnectionString);
        }

        if (string.IsNullOrWhiteSpace(builder.SearchPath))
            builder.SearchPath = $"{schema},public";

        builder.Pooling = true;
        if (builder.MaxPoolSize == 100)
            builder.MaxPoolSize = 80;

        if (builder.CommandTimeout == 0)
            builder.CommandTimeout = 30;

        return builder.ConnectionString;
    }

    public static string NormalizeRedis(string rawRedisUrl)
    {
        if (string.IsNullOrWhiteSpace(rawRedisUrl))
            return "localhost:6379";

        if (!rawRedisUrl.StartsWith("redis://", StringComparison.OrdinalIgnoreCase) &&
            !rawRedisUrl.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase))
        {
            return rawRedisUrl;
        }

        var uri = new Uri(rawRedisUrl);
        var ssl = uri.Scheme.Equals("rediss", StringComparison.OrdinalIgnoreCase);
        var hostPort = $"{uri.Host}:{(uri.Port > 0 ? uri.Port : 6379)}";
        var options = new List<string> { hostPort, "abortConnect=false" };

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var userInfo = uri.UserInfo.Split(':', 2);
            if (userInfo.Length == 2)
            {
                if (!string.IsNullOrEmpty(userInfo[0]) && !userInfo[0].Equals("default", StringComparison.OrdinalIgnoreCase))
                    options.Add($"user={Uri.UnescapeDataString(userInfo[0])}");
                options.Add($"password={Uri.UnescapeDataString(userInfo[1])}");
            }
            else if (userInfo.Length == 1 && !string.IsNullOrEmpty(userInfo[0]))
            {
                options.Add($"password={Uri.UnescapeDataString(userInfo[0])}");
            }
        }

        if (ssl)
            options.Add("ssl=true");

        return string.Join(',', options);
    }
}
