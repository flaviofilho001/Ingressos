namespace Ingressos.ReservationService.Domain.Enums;

/// <summary>
/// Ciclo de vida de uma reserva temporaria, alinhado ao contrato do kit esd-carga-tickets.
/// </summary>
public enum StatusReserva
{
    Reservada = 0,
    Confirmada = 1,
    Recusada = 2,
    Cancelada = 3,
    Expirada = 4
}

public static class StatusReservaExtensions
{
    public static string ToContractString(this StatusReserva status) => status switch
    {
        StatusReserva.Reservada => "reservada",
        StatusReserva.Confirmada => "confirmada",
        StatusReserva.Recusada => "recusada",
        StatusReserva.Cancelada => "cancelada",
        StatusReserva.Expirada => "expirada",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };
}
