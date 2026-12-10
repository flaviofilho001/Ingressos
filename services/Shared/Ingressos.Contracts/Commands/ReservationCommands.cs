namespace Ingressos.Contracts.Commands;

/// <summary>
/// Comando enviado pela SAGA (OrderSagaService) apos pagamento aprovado para efetivar os assentos como 'vendido'.
/// </summary>
public sealed record ConfirmSeatReservationCommand(
    string ReservaId,
    string PaymentIdempotencyKey,
    int ValorCobradoCentavos);

/// <summary>
/// Comando de compensacao enviado pela SAGA quando o pagamento e recusado ou falha, liberando os assentos.
/// </summary>
public sealed record ReleaseSeatCommand(
    string ReservaId,
    string Motivo);
