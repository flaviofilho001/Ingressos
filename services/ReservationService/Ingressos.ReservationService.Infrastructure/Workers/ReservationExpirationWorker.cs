using Ingressos.Contracts.Events;
using Ingressos.ReservationService.Domain.Repositories;
using Ingressos.ReservationService.Infrastructure.Caching;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ingressos.ReservationService.Infrastructure.Workers;

/// <summary>
/// Worker em background que varre reservas com TTL vencido (FOR UPDATE SKIP LOCKED),
/// devolve assentos para 'disponivel', publica SeatReservationExpiredEvent via Outbox e invalida o Redis.
/// </summary>
public sealed class ReservationExpirationWorker : BackgroundService
{
    private const int BatchSize = 100;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ReservationExpirationWorker> _logger;

    public ReservationExpirationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<ReservationExpirationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                int processadas;
                do
                {
                    processadas = await ProcessBatchAsync(stoppingToken);
                }
                while (processadas == BatchSize && !stoppingToken.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao processar lote de expiracao de reservas.");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var reservations = scope.ServiceProvider.GetRequiredService<IReservationRepository>();
        var seats = scope.ServiceProvider.GetRequiredService<ISeatRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var publishEndpoint = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();
        var cache = scope.ServiceProvider.GetRequiredService<ISeatCacheInvalidator>();

        var setoresPorEvento = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var count = 0;

        await uow.ExecuteInTransactionAsync(async token =>
        {
            var agora = DateTimeOffset.UtcNow;
            var expiradas = await reservations.GetExpiredBatchWithLockAsync(agora, BatchSize, token);
            if (expiradas.Count == 0)
                return;

            count = expiradas.Count;

            foreach (var grupoEvento in expiradas.GroupBy(r => r.EventoId, StringComparer.Ordinal))
            {
                var todosAssentosIds = grupoEvento
                    .SelectMany(r => r.Assentos.Select(a => a.AssentoId))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                var assentos = await seats.GetByIdsWithLockAsync(grupoEvento.Key, todosAssentosIds, token);
                var mapaAssentos = assentos.ToDictionary(a => a.AssentoId, StringComparer.Ordinal);

                foreach (var reserva in grupoEvento)
                {
                    if (!reserva.Expirar(agora))
                        continue;

                    var idsReserva = reserva.Assentos.Select(a => a.AssentoId).ToList();
                    foreach (var aid in idsReserva)
                    {
                        if (mapaAssentos.TryGetValue(aid, out var assento))
                        {
                            assento.Liberar();
                            if (!setoresPorEvento.TryGetValue(grupoEvento.Key, out var set))
                            {
                                set = new HashSet<string>(StringComparer.Ordinal);
                                setoresPorEvento[grupoEvento.Key] = set;
                            }
                            set.Add(assento.Setor);
                        }
                    }

                    await publishEndpoint.Publish(new SeatReservationExpiredEvent(
                        reserva.ReservaId,
                        reserva.EventoId,
                        idsReserva,
                        agora), token);
                }

                seats.UpdateRange(assentos);
            }

            await uow.CommitAsync(token);
        }, ct);

        foreach (var (eventoId, setores) in setoresPorEvento)
            await cache.InvalidateSectorsAsync(eventoId, setores, ct);

        if (count > 0)
            _logger.LogInformation("Expiradas {Count} reservas vencidas e liberados respectivos assentos.", count);

        return count;
    }
}
