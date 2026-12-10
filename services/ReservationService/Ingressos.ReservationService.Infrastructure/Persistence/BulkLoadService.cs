using System.Text.Json.Serialization;
using Ingressos.ReservationService.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Ingressos.ReservationService.Infrastructure.Persistence;

public sealed record CargaPayload(
    [property: JsonPropertyName("config")] CargaConfig? Config,
    [property: JsonPropertyName("locais")] List<CargaLocal> Locais,
    [property: JsonPropertyName("eventos")] List<CargaEvento> Eventos,
    [property: JsonPropertyName("usuarios")] List<CargaUsuario>? Usuarios);

public sealed record CargaConfig(
    [property: JsonPropertyName("ttl_reserva_segundos")] int TtlReservaSegundos,
    [property: JsonPropertyName("atraso_pagamento_ms")] int AtrasoPagamentoMs);

public sealed record CargaLocal(
    [property: JsonPropertyName("local_id")] string LocalId,
    [property: JsonPropertyName("nome")] string Nome,
    [property: JsonPropertyName("setores")] List<CargaSetor> Setores);

public sealed record CargaSetor(
    [property: JsonPropertyName("setor")] string Setor,
    [property: JsonPropertyName("preco")] int Preco,
    [property: JsonPropertyName("assentos")] List<string> Assentos);

public sealed record CargaEvento(
    [property: JsonPropertyName("evento_id")] string EventoId,
    [property: JsonPropertyName("nome")] string Nome,
    [property: JsonPropertyName("local_id")] string LocalId,
    [property: JsonPropertyName("data")] DateTimeOffset Data);

public sealed record CargaUsuario(
    [property: JsonPropertyName("usuario_id")] string UsuarioId,
    [property: JsonPropertyName("nome")] string Nome,
    [property: JsonPropertyName("email")] string Email);

public interface IBulkLoadService
{
    Task ResetAsync(CancellationToken ct = default);
    Task LoadAsync(CargaPayload payload, CancellationToken ct = default);
}

/// <summary>
/// Usa PostgreSQL COPY (NpgsqlBinaryImporter) para carregar 21.450+ assentos e 50.000 usuarios em menos de 1 segundo.
/// </summary>
public sealed class BulkLoadService : IBulkLoadService
{
    private readonly ReservationDbContext _context;

    public BulkLoadService(ReservationDbContext context) => _context = context;

    public async Task ResetAsync(CancellationToken ct = default)
    {
        var conn = (NpgsqlConnection)_context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);

        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                TRUNCATE TABLE reservation_schema.reserva_assentos, reservation_schema.reservas RESTART IDENTITY CASCADE;
                UPDATE reservation_schema.assentos SET status = 0;
                DO $$
                BEGIN
                    IF to_regclass('reservation_schema."OutboxMessage"') IS NOT NULL THEN
                        TRUNCATE TABLE reservation_schema."OutboxMessage", reservation_schema."OutboxState", reservation_schema."InboxState" RESTART IDENTITY CASCADE;
                    END IF;
                END $$;
                """;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task LoadAsync(CargaPayload payload, CancellationToken ct = default)
    {
        var conn = (NpgsqlConnection)_context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);

        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var truncate = conn.CreateCommand())
        {
            truncate.Transaction = tx;
            truncate.CommandText = """
                TRUNCATE TABLE
                    reservation_schema.reserva_assentos,
                    reservation_schema.reservas,
                    reservation_schema.assentos,
                    reservation_schema.eventos,
                    reservation_schema.locais,
                    reservation_schema.usuarios
                RESTART IDENTITY CASCADE;
                DO $$
                BEGIN
                    IF to_regclass('reservation_schema."OutboxMessage"') IS NOT NULL THEN
                        TRUNCATE TABLE reservation_schema."OutboxMessage", reservation_schema."OutboxState", reservation_schema."InboxState" RESTART IDENTITY CASCADE;
                    END IF;
                END $$;
                """;
            await truncate.ExecuteNonQueryAsync(ct);
        }

        // 1. COPY locais
        await using (var writer = await conn.BeginBinaryImportAsync(
            "COPY reservation_schema.locais (local_id, nome) FROM STDIN (FORMAT BINARY)", ct))
        {
            foreach (var local in payload.Locais)
            {
                await writer.StartRowAsync(ct);
                await writer.WriteAsync(local.LocalId, NpgsqlDbType.Text, ct);
                await writer.WriteAsync(local.Nome, NpgsqlDbType.Text, ct);
            }
            await writer.CompleteAsync(ct);
        }

        // 2. COPY eventos
        await using (var writer = await conn.BeginBinaryImportAsync(
            "COPY reservation_schema.eventos (evento_id, nome, local_id, data) FROM STDIN (FORMAT BINARY)", ct))
        {
            foreach (var ev in payload.Eventos)
            {
                await writer.StartRowAsync(ct);
                await writer.WriteAsync(ev.EventoId, NpgsqlDbType.Text, ct);
                await writer.WriteAsync(ev.Nome, NpgsqlDbType.Text, ct);
                await writer.WriteAsync(ev.LocalId, NpgsqlDbType.Text, ct);
                await writer.WriteAsync(ev.Data.ToUniversalTime(), NpgsqlDbType.TimestampTz, ct);
            }
            await writer.CompleteAsync(ct);
        }

        // 3. COPY assentos por evento (21.450 linhas no kit oficial)
        var locaisPorId = payload.Locais.ToDictionary(l => l.LocalId, StringComparer.Ordinal);
        await using (var writer = await conn.BeginBinaryImportAsync(
            "COPY reservation_schema.assentos (evento_id, assento_id, setor, preco_centavos, status) FROM STDIN (FORMAT BINARY)", ct))
        {
            foreach (var ev in payload.Eventos)
            {
                if (!locaisPorId.TryGetValue(ev.LocalId, out var local))
                    continue;

                foreach (var setor in local.Setores)
                {
                    foreach (var assentoId in setor.Assentos)
                    {
                        await writer.StartRowAsync(ct);
                        await writer.WriteAsync(ev.EventoId, NpgsqlDbType.Text, ct);
                        await writer.WriteAsync(assentoId, NpgsqlDbType.Text, ct);
                        await writer.WriteAsync(setor.Setor, NpgsqlDbType.Text, ct);
                        await writer.WriteAsync(setor.Preco, NpgsqlDbType.Integer, ct);
                        await writer.WriteAsync((int)StatusAssento.Disponivel, NpgsqlDbType.Integer, ct);
                    }
                }
            }
            await writer.CompleteAsync(ct);
        }

        // 4. COPY usuarios (50.000 linhas no kit oficial)
        if (payload.Usuarios is { Count: > 0 })
        {
            await using var writer = await conn.BeginBinaryImportAsync(
                "COPY reservation_schema.usuarios (usuario_id, nome, email) FROM STDIN (FORMAT BINARY)", ct);

            foreach (var u in payload.Usuarios)
            {
                await writer.StartRowAsync(ct);
                await writer.WriteAsync(u.UsuarioId, NpgsqlDbType.Text, ct);
                await writer.WriteAsync(u.Nome, NpgsqlDbType.Text, ct);
                await writer.WriteAsync(u.Email, NpgsqlDbType.Text, ct);
            }
            await writer.CompleteAsync(ct);
        }

        // 5. Upsert configuracao dinamica (ttl_reserva_segundos e atraso_pagamento_ms)
        var ttl = payload.Config?.TtlReservaSegundos is > 0 ? payload.Config.TtlReservaSegundos : 300;
        var atraso = payload.Config?.AtrasoPagamentoMs is >= 0 ? payload.Config.AtrasoPagamentoMs : 3000;

        await using (var cfgCmd = conn.CreateCommand())
        {
            cfgCmd.Transaction = tx;
            cfgCmd.CommandText = """
                INSERT INTO reservation_schema.configuracao_sistema (id, ttl_reserva_segundos, atraso_pagamento_ms, atualizado_em)
                VALUES (1, @ttl, @atraso, NOW())
                ON CONFLICT (id) DO UPDATE
                SET ttl_reserva_segundos = EXCLUDED.ttl_reserva_segundos,
                    atraso_pagamento_ms = EXCLUDED.atraso_pagamento_ms,
                    atualizado_em = NOW();
                """;
            cfgCmd.Parameters.AddWithValue("ttl", ttl);
            cfgCmd.Parameters.AddWithValue("atraso", atraso);
            await cfgCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
