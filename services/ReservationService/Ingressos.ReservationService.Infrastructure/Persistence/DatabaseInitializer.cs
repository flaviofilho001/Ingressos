using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Ingressos.ReservationService.Infrastructure.Persistence;

/// <summary>
/// Garante que o schema reservation_schema e as tabelas deste DbContext existam no startup
/// mesmo quando outros microsservicos compartilham o mesmo banco PostgreSQL em schemas distintos.
/// </summary>
public static class DatabaseInitializer
{
    public static async Task EnsureInitializedAsync(ReservationDbContext context, CancellationToken ct = default)
    {
        await context.Database.ExecuteSqlRawAsync(
            $"CREATE SCHEMA IF NOT EXISTS {ReservationDbContext.Schema};",
            ct);

        var conn = (NpgsqlConnection)context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);

        bool exists;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT to_regclass('reservation_schema.configuracao_sistema') IS NOT NULL;";
            exists = (bool)(await cmd.ExecuteScalarAsync(ct) ?? false);
        }

        if (!exists)
        {
            var creator = context.Database.GetService<IRelationalDatabaseCreator>();
            await creator.CreateTablesAsync(ct);
        }

        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO reservation_schema.configuracao_sistema (id, ttl_reserva_segundos, atraso_pagamento_ms, atualizado_em)
            VALUES (1, 300, 3000, NOW())
            ON CONFLICT (id) DO NOTHING;
            """,
            ct);
    }
}
