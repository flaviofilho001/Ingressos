using System.Data;
using Ingressos.ReservationService.Domain.Entities;
using Ingressos.ReservationService.Domain.Enums;
using Ingressos.ReservationService.Domain.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Ingressos.ReservationService.Infrastructure.Persistence.Repositories;

public sealed class SeatRepository : ISeatRepository
{
    private readonly ReservationDbContext _context;

    public SeatRepository(ReservationDbContext context) => _context = context;

    public async Task<IReadOnlyList<Assento>> GetByIdsWithLockAsync(
        string eventoId,
        IEnumerable<string> assentoIds,
        CancellationToken ct = default)
    {
        var ordenados = assentoIds
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        if (ordenados.Length == 0)
            return [];

        var pEvento = new NpgsqlParameter("p0", NpgsqlDbType.Text) { Value = eventoId };
        var pAssentos = new NpgsqlParameter("p1", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = ordenados };

        // ORDER BY assento_id + FOR UPDATE garante ordem deterministica de lock e elimina deadlocks sob corrida.
        return await _context.Assentos
            .FromSqlRaw(
                """
                SELECT evento_id, assento_id, setor, preco_centavos, status
                FROM reservation_schema.assentos
                WHERE evento_id = @p0 AND assento_id = ANY(@p1)
                ORDER BY assento_id
                FOR UPDATE
                """,
                pEvento,
                pAssentos)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Assento>> GetByEventAndSectorAsync(
        string eventoId,
        string? setor,
        CancellationToken ct = default)
    {
        var query = _context.Assentos
            .AsNoTracking()
            .Where(a => a.EventoId == eventoId);

        if (!string.IsNullOrWhiteSpace(setor))
            query = query.Where(a => a.Setor == setor);

        return await query
            .OrderBy(a => a.AssentoId)
            .ToListAsync(ct);
    }

    public void UpdateRange(IEnumerable<Assento> assentos)
    {
        _context.Assentos.UpdateRange(assentos);
    }
}

public sealed class ReservationRepository : IReservationRepository
{
    private readonly ReservationDbContext _context;

    public ReservationRepository(ReservationDbContext context) => _context = context;

    public async Task<Reserva?> GetByIdAsync(string reservaId, CancellationToken ct = default)
    {
        return await _context.Reservas
            .Include(r => r.Assentos)
            .FirstOrDefaultAsync(r => r.ReservaId == reservaId, ct);
    }

    public async Task<Reserva?> GetByIdWithLockAsync(string reservaId, CancellationToken ct = default)
    {
        var reserva = await _context.Reservas
            .FromSqlRaw(
                """
                SELECT reserva_id, evento_id, usuario_id, status, valor_total_centavos,
                       expira_em, idempotency_key, criada_em, atualizada_em
                FROM reservation_schema.reservas
                WHERE reserva_id = {0}
                FOR UPDATE
                """,
                reservaId)
            .FirstOrDefaultAsync(ct);

        if (reserva is not null)
        {
            await _context.Entry(reserva)
                .Collection(r => r.Assentos)
                .LoadAsync(ct);
        }

        return reserva;
    }

    public async Task<Reserva?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default)
    {
        return await _context.Reservas
            .AsNoTracking()
            .Include(r => r.Assentos)
            .FirstOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey, ct);
    }

    public async Task<IReadOnlyList<Reserva>> GetByEventAsync(string eventoId, CancellationToken ct = default)
    {
        return await _context.Reservas
            .AsNoTracking()
            .Include(r => r.Assentos)
            .Where(r => r.EventoId == eventoId)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Reserva>> GetExpiredBatchWithLockAsync(
        DateTimeOffset agora,
        int batchSize,
        CancellationToken ct = default)
    {
        var reservas = await _context.Reservas
            .FromSqlRaw(
                """
                SELECT reserva_id, evento_id, usuario_id, status, valor_total_centavos,
                       expira_em, idempotency_key, criada_em, atualizada_em
                FROM reservation_schema.reservas
                WHERE status = {0} AND expira_em <= {1}
                ORDER BY expira_em
                LIMIT {2}
                FOR UPDATE SKIP LOCKED
                """,
                (int)StatusReserva.Reservada,
                agora,
                batchSize)
            .ToListAsync(ct);

        if (reservas.Count > 0)
        {
            var ids = reservas.Select(r => r.ReservaId).ToArray();
            await _context.ReservaAssentos
                .Where(ra => ids.Contains(ra.ReservaId))
                .LoadAsync(ct);
        }

        return reservas;
    }

    public async Task AddAsync(Reserva reserva, CancellationToken ct = default)
    {
        await _context.Reservas.AddAsync(reserva, ct);
    }
}

public sealed class EventRepository : IEventRepository
{
    private readonly ReservationDbContext _context;

    public EventRepository(ReservationDbContext context) => _context = context;

    public async Task<bool> ExistsAsync(string eventoId, CancellationToken ct = default)
    {
        return await _context.Eventos
            .AsNoTracking()
            .AnyAsync(e => e.EventoId == eventoId, ct);
    }

    public async Task<ConfiguracaoSistema> GetConfigAsync(CancellationToken ct = default)
    {
        var config = await _context.Configuracoes
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == 1, ct);

        return config ?? new ConfiguracaoSistema(ttlReservaSegundos: 300, atrasoPagamentoMs: 3000);
    }
}

public sealed class UnitOfWork : IUnitOfWork
{
    private readonly ReservationDbContext _context;

    public UnitOfWork(ReservationDbContext context) => _context = context;

    public Task<int> CommitAsync(CancellationToken ct = default) =>
        _context.SaveChangesAsync(ct);

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct = default)
    {
        if (_context.Database.CurrentTransaction is not null)
        {
            await operation(ct);
            return;
        }

        await using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            await operation(ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken ct = default)
    {
        if (_context.Database.CurrentTransaction is not null)
            return await operation(ct);

        await using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var result = await operation(ct);
            await tx.CommitAsync(ct);
            return result;
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }
}
