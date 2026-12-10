using Ingressos.Contracts.Commands;
using Ingressos.Contracts.Events;
using Ingressos.ReservationService.Domain.Enums;
using Ingressos.ReservationService.Domain.Repositories;
using Ingressos.ReservationService.Infrastructure.Caching;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Ingressos.ReservationService.Infrastructure.Messaging;

/// <summary>
/// Consumidor de compensacao da SAGA: libera os assentos quando o pagamento e recusado ou falha.
/// </summary>
public sealed class ReleaseSeatConsumer : IConsumer<ReleaseSeatCommand>
{
    private readonly IReservationRepository _reservations;
    private readonly ISeatRepository _seats;
    private readonly IUnitOfWork _uow;
    private readonly ISeatCacheInvalidator _cache;
    private readonly ILogger<ReleaseSeatConsumer> _logger;

    public ReleaseSeatConsumer(
        IReservationRepository reservations,
        ISeatRepository seats,
        IUnitOfWork uow,
        ISeatCacheInvalidator cache,
        ILogger<ReleaseSeatConsumer> logger)
    {
        _reservations = reservations;
        _seats = seats;
        _uow = uow;
        _cache = cache;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<ReleaseSeatCommand> context)
    {
        var cmd = context.Message;
        var ct = context.CancellationToken;
        string? eventoId = null;
        HashSet<string>? setores = null;

        await _uow.ExecuteInTransactionAsync(async token =>
        {
            var reserva = await _reservations.GetByIdWithLockAsync(cmd.ReservaId, token);
            if (reserva is null)
            {
                _logger.LogWarning("ReleaseSeatCommand ignorado: reserva {ReservaId} nao encontrada.", cmd.ReservaId);
                return;
            }

            if (reserva.Status is StatusReserva.Recusada or StatusReserva.Cancelada or StatusReserva.Expirada)
            {
                // Idempotente: ja compensada ou expirada anteriormente.
                return;
            }

            if (reserva.Status == StatusReserva.Confirmada)
            {
                _logger.LogWarning("ReleaseSeatCommand ignorado: reserva {ReservaId} ja esta confirmada.", cmd.ReservaId);
                return;
            }

            var agora = DateTimeOffset.UtcNow;
            reserva.Recusar(agora);

            var assentoIds = reserva.Assentos.Select(a => a.AssentoId).ToList();
            var assentos = await _seats.GetByIdsWithLockAsync(reserva.EventoId, assentoIds, token);

            foreach (var assento in assentos)
                assento.Liberar();

            _seats.UpdateRange(assentos);

            await context.Publish(new SeatReleasedEvent(
                reserva.ReservaId,
                reserva.EventoId,
                assentoIds,
                cmd.Motivo,
                agora), token);

            await _uow.CommitAsync(token);

            eventoId = reserva.EventoId;
            setores = assentos.Select(a => a.Setor).ToHashSet(StringComparer.Ordinal);
        }, ct);

        if (eventoId is not null && setores is { Count: > 0 })
            await _cache.InvalidateSectorsAsync(eventoId, setores, ct);
    }
}

/// <summary>
/// Consumidor de efetivacao da SAGA: marca reserva como confirmada e assentos como 'vendido'.
/// </summary>
public sealed class ConfirmSeatReservationConsumer : IConsumer<ConfirmSeatReservationCommand>
{
    private readonly IReservationRepository _reservations;
    private readonly ISeatRepository _seats;
    private readonly IUnitOfWork _uow;
    private readonly ISeatCacheInvalidator _cache;
    private readonly ILogger<ConfirmSeatReservationConsumer> _logger;

    public ConfirmSeatReservationConsumer(
        IReservationRepository reservations,
        ISeatRepository seats,
        IUnitOfWork uow,
        ISeatCacheInvalidator cache,
        ILogger<ConfirmSeatReservationConsumer> logger)
    {
        _reservations = reservations;
        _seats = seats;
        _uow = uow;
        _cache = cache;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<ConfirmSeatReservationCommand> context)
    {
        var cmd = context.Message;
        var ct = context.CancellationToken;
        string? eventoId = null;
        HashSet<string>? setores = null;

        await _uow.ExecuteInTransactionAsync(async token =>
        {
            var reserva = await _reservations.GetByIdWithLockAsync(cmd.ReservaId, token);
            if (reserva is null)
            {
                _logger.LogWarning("ConfirmSeatReservationCommand ignorado: reserva {ReservaId} nao encontrada.", cmd.ReservaId);
                return;
            }

            if (reserva.Status == StatusReserva.Confirmada)
                return;

            var agora = DateTimeOffset.UtcNow;
            if (!reserva.Confirmar(agora))
            {
                _logger.LogWarning(
                    "ConfirmSeatReservationCommand ignorado: reserva {ReservaId} em estado {Status}.",
                    cmd.ReservaId,
                    reserva.Status);
                return;
            }

            var assentoIds = reserva.Assentos.Select(a => a.AssentoId).ToList();
            var assentos = await _seats.GetByIdsWithLockAsync(reserva.EventoId, assentoIds, token);

            foreach (var assento in assentos)
                assento.ConfirmarVenda();

            _seats.UpdateRange(assentos);

            await context.Publish(new SeatReservationConfirmedEvent(
                reserva.ReservaId,
                reserva.EventoId,
                reserva.UsuarioId,
                assentoIds,
                reserva.ValorTotalCentavos,
                agora), token);

            await _uow.CommitAsync(token);

            eventoId = reserva.EventoId;
            setores = assentos.Select(a => a.Setor).ToHashSet(StringComparer.Ordinal);
        }, ct);

        if (eventoId is not null && setores is { Count: > 0 })
            await _cache.InvalidateSectorsAsync(eventoId, setores, ct);
    }
}
