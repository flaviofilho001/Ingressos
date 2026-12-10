using Ingressos.ReservationService.Domain.Entities;

namespace Ingressos.ReservationService.Domain.Repositories;

public interface ISeatRepository
{
    /// <summary>
    /// Carrega assentos ordenados por AssentoId usando SELECT ... FOR UPDATE para evitar deadlocks sob concorrencia.
    /// </summary>
    Task<IReadOnlyList<Assento>> GetByIdsWithLockAsync(
        string eventoId,
        IEnumerable<string> assentoIds,
        CancellationToken ct = default);

    Task<IReadOnlyList<Assento>> GetByEventAndSectorAsync(
        string eventoId,
        string? setor,
        CancellationToken ct = default);

    void UpdateRange(IEnumerable<Assento> assentos);
}

public interface IReservationRepository
{
    Task<Reserva?> GetByIdAsync(string reservaId, CancellationToken ct = default);

    Task<Reserva?> GetByIdWithLockAsync(string reservaId, CancellationToken ct = default);

    Task<Reserva?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);

    Task<IReadOnlyList<Reserva>> GetByEventAsync(string eventoId, CancellationToken ct = default);

    /// <summary>
    /// Busca lote de reservas expiradas usando FOR UPDATE SKIP LOCKED para permitir escalabilidade horizontal do worker.
    /// </summary>
    Task<IReadOnlyList<Reserva>> GetExpiredBatchWithLockAsync(
        DateTimeOffset agora,
        int batchSize,
        CancellationToken ct = default);

    Task AddAsync(Reserva reserva, CancellationToken ct = default);
}

public interface IEventRepository
{
    Task<bool> ExistsAsync(string eventoId, CancellationToken ct = default);

    Task<ConfiguracaoSistema> GetConfigAsync(CancellationToken ct = default);
}

public interface IUnitOfWork
{
    Task<int> CommitAsync(CancellationToken ct = default);

    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct = default);

    Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> operation, CancellationToken ct = default);
}
