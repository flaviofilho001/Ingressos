namespace Ingressos.Contracts.Events;

/// <summary>
/// Publicado atomicamente via Transactional Outbox quando uma reserva temporaria e criada.
/// </summary>
public sealed record SeatReservedEvent(
    string ReservaId,
    string EventoId,
    string UsuarioId,
    IReadOnlyList<string> AssentoIds,
    int ValorTotalCentavos,
    DateTimeOffset ExpiraEm,
    string IdempotencyKey,
    DateTimeOffset OcorridoEm);

/// <summary>
/// Publicado quando o pagamento e confirmado e os assentos passam para o estado 'vendido'.
/// </summary>
public sealed record SeatReservationConfirmedEvent(
    string ReservaId,
    string EventoId,
    string UsuarioId,
    IReadOnlyList<string> AssentoIds,
    int ValorTotalCentavos,
    DateTimeOffset OcorridoEm);

/// <summary>
/// Publicado quando uma reserva e cancelada/recusada (compensacao da SAGA) e os assentos voltam a ficar disponiveis.
/// </summary>
public sealed record SeatReleasedEvent(
    string ReservaId,
    string EventoId,
    IReadOnlyList<string> AssentoIds,
    string Motivo,
    DateTimeOffset OcorridoEm);

/// <summary>
/// Publicado pelo worker de TTL quando uma reserva nao paga expira e os assentos voltam a ficar disponiveis.
/// </summary>
public sealed record SeatReservationExpiredEvent(
    string ReservaId,
    string EventoId,
    IReadOnlyList<string> AssentoIds,
    DateTimeOffset OcorridoEm);
