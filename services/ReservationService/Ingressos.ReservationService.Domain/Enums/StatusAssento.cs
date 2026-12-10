namespace Ingressos.ReservationService.Domain.Enums;

/// <summary>
/// Estados possiveis de um assento no catalogo, alinhados ao contrato do kit esd-carga-tickets.
/// </summary>
public enum StatusAssento
{
    Disponivel = 0,
    Reservado = 1,
    Vendido = 2
}

public static class StatusAssentoExtensions
{
    public static string ToContractString(this StatusAssento status) => status switch
    {
        StatusAssento.Disponivel => "disponivel",
        StatusAssento.Reservado => "reservado",
        StatusAssento.Vendido => "vendido",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };
}
