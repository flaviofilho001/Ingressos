using Microsoft.EntityFrameworkCore;

namespace Ingressos.ReservationService.Infrastructure.Persistence;

/// <summary>
/// Garante que o schema reservation_schema e todas as tabelas existam no startup (local e Railway).
/// </summary>
public static class DatabaseInitializer
{
    public static async Task EnsureInitializedAsync(ReservationDbContext context, CancellationToken ct = default)
    {
        await context.Database.ExecuteSqlRawAsync(
            $"CREATE SCHEMA IF NOT EXISTS {ReservationDbContext.Schema};",
            ct);

        await context.Database.EnsureCreatedAsync(ct);

        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO reservation_schema.configuracao_sistema (id, ttl_reserva_segundos, atraso_pagamento_ms, atualizado_em)
            VALUES (1, 300, 3000, NOW())
            ON CONFLICT (id) DO NOTHING;
            """,
            ct);
    }
}
