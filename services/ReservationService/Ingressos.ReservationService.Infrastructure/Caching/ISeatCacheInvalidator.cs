namespace Ingressos.ReservationService.Infrastructure.Caching;

/// <summary>
/// Contrato leve para invalidacao de cache de assentos a partir de consumidores e workers.
/// </summary>
public interface ISeatCacheInvalidator
{
    Task InvalidateSectorsAsync(string eventoId, IEnumerable<string> setores, CancellationToken ct = default);
}

public sealed class NullSeatCacheInvalidator : ISeatCacheInvalidator
{
    public Task InvalidateSectorsAsync(string eventoId, IEnumerable<string> setores, CancellationToken ct = default) =>
        Task.CompletedTask;
}
