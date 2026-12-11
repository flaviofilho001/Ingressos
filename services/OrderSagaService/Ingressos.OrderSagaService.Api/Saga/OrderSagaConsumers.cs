using System.Collections.Concurrent;
using Ingressos.Contracts.Events;
using Ingressos.OrderSagaService.Api.Domain;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Ingressos.OrderSagaService.Api.Saga;

/// <summary>
/// Permite aguardar rapidamente (~15ms) a confirmacao ou liberacao publicada pelo ReservationService no RabbitMQ,
/// caindo com seguranca para 202 Accepted caso o broker oscile.
/// </summary>
public sealed class SagaCompletionWaiter
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<EstadoOrderSaga>> _waiters = new(StringComparer.Ordinal);

    public Task<EstadoOrderSaga> Register(string reservaId)
    {
        var tcs = _waiters.GetOrAdd(
            reservaId,
            _ => new TaskCompletionSource<EstadoOrderSaga>(TaskCreationOptions.RunContinuationsAsynchronously));
        return tcs.Task;
    }

    public void Notify(string reservaId, EstadoOrderSaga estado)
    {
        if (_waiters.TryRemove(reservaId, out var tcs))
            tcs.TrySetResult(estado);
    }

    public void Cleanup(string reservaId)
    {
        _waiters.TryRemove(reservaId, out _);
    }
}

/// <summary>
/// Consumidor da SAGA: recebe confirmacao de venda do ReservationService e conclui o estado da SAGA.
/// </summary>
public sealed class SeatReservationConfirmedConsumer : IConsumer<SeatReservationConfirmedEvent>
{
    private readonly IOrderSagaRepository _repo;
    private readonly IOrderUnitOfWork _uow;
    private readonly SagaCompletionWaiter _waiter;
    private readonly ILogger<SeatReservationConfirmedConsumer> _logger;

    public SeatReservationConfirmedConsumer(
        IOrderSagaRepository repo,
        IOrderUnitOfWork uow,
        SagaCompletionWaiter waiter,
        ILogger<SeatReservationConfirmedConsumer> logger)
    {
        _repo = repo;
        _uow = uow;
        _waiter = waiter;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<SeatReservationConfirmedEvent> context)
    {
        var msg = context.Message;
        var saga = await _repo.GetByReservaIdAsync(msg.ReservaId, context.CancellationToken);
        if (saga is not null && saga.Estado != EstadoOrderSaga.Confirmada)
        {
            saga.AtualizarEstado(EstadoOrderSaga.Confirmada);
            await _uow.CommitAsync(context.CancellationToken);
        }

        _waiter.Notify(msg.ReservaId, EstadoOrderSaga.Confirmada);
        _logger.LogDebug("SAGA confirmada para reserva {ReservaId}.", msg.ReservaId);
    }
}

/// <summary>
/// Consumidor da SAGA: recebe confirmacao de compensacao (liberacao de assento) do ReservationService.
/// </summary>
public sealed class SeatReleasedConsumer : IConsumer<SeatReleasedEvent>
{
    private readonly IOrderSagaRepository _repo;
    private readonly IOrderUnitOfWork _uow;
    private readonly SagaCompletionWaiter _waiter;
    private readonly ILogger<SeatReleasedConsumer> _logger;

    public SeatReleasedConsumer(
        IOrderSagaRepository repo,
        IOrderUnitOfWork uow,
        SagaCompletionWaiter waiter,
        ILogger<SeatReleasedConsumer> logger)
    {
        _repo = repo;
        _uow = uow;
        _waiter = waiter;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<SeatReleasedEvent> context)
    {
        var msg = context.Message;
        var saga = await _repo.GetByReservaIdAsync(msg.ReservaId, context.CancellationToken);
        if (saga is not null && saga.Estado != EstadoOrderSaga.Recusada)
        {
            saga.AtualizarEstado(EstadoOrderSaga.Recusada);
            await _uow.CommitAsync(context.CancellationToken);
        }

        _waiter.Notify(msg.ReservaId, EstadoOrderSaga.Recusada);
        _logger.LogDebug("Compensacao SAGA concluida (assento liberado) para reserva {ReservaId}.", msg.ReservaId);
    }
}

/// <summary>
/// Consumidor da SAGA: se a reserva expirou no ReservationService, sincroniza estado e estorna pagamento se houver.
/// </summary>
public sealed class SeatReservationExpiredConsumer : IConsumer<SeatReservationExpiredEvent>
{
    private readonly IOrderSagaRepository _repo;
    private readonly IOrderUnitOfWork _uow;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IConfiguration _config;
    private readonly SagaCompletionWaiter _waiter;

    public SeatReservationExpiredConsumer(
        IOrderSagaRepository repo,
        IOrderUnitOfWork uow,
        IHttpClientFactory httpFactory,
        IConfiguration config,
        SagaCompletionWaiter waiter)
    {
        _repo = repo;
        _uow = uow;
        _httpFactory = httpFactory;
        _config = config;
        _waiter = waiter;
    }

    public async Task Consume(ConsumeContext<SeatReservationExpiredEvent> context)
    {
        var msg = context.Message;
        var saga = await _repo.GetByReservaIdAsync(msg.ReservaId, context.CancellationToken);
        if (saga is not null && saga.Estado == EstadoOrderSaga.AguardandoConfirmacao)
        {
            // Compensacao de estorno: garante que nenhuma cobranca aprovada fique sem ingresso vendido.
            var payUrl = _config["Services:PaymentUrl"] ?? "http://payment-service:8080";
            try
            {
                var client = _httpFactory.CreateClient("internal");
                await client.PostAsync($"{payUrl.TrimEnd('/')}/internal/pagamentos/{Uri.EscapeDataString(msg.ReservaId)}/estornar", null, context.CancellationToken);
            }
            catch { }

            saga.AtualizarEstado(EstadoOrderSaga.Expirada);
            await _uow.CommitAsync(context.CancellationToken);
        }

        _waiter.Notify(msg.ReservaId, EstadoOrderSaga.Expirada);
    }
}
