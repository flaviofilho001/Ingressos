using Ingressos.ReservationService.Domain.Enums;

namespace Ingressos.ReservationService.Domain.Entities;

public sealed class Reserva
{
    private readonly List<ReservaAssento> _assentos = [];

    public string ReservaId { get; private set; } = default!;
    public string EventoId { get; private set; } = default!;
    public string UsuarioId { get; private set; } = default!;
    public StatusReserva Status { get; private set; } = StatusReserva.Reservada;
    public int ValorTotalCentavos { get; private set; }
    public DateTimeOffset ExpiraEm { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public DateTimeOffset CriadaEm { get; private set; }
    public DateTimeOffset? AtualizadaEm { get; private set; }

    public IReadOnlyCollection<ReservaAssento> Assentos => _assentos.AsReadOnly();

    private Reserva() { }

    public Reserva(
        string reservaId,
        string eventoId,
        string usuarioId,
        IEnumerable<string> assentoIds,
        int valorTotalCentavos,
        DateTimeOffset expiraEm,
        string? idempotencyKey)
    {
        ReservaId = reservaId;
        EventoId = eventoId;
        UsuarioId = usuarioId;
        ValorTotalCentavos = valorTotalCentavos;
        ExpiraEm = expiraEm;
        IdempotencyKey = idempotencyKey;
        Status = StatusReserva.Reservada;
        CriadaEm = DateTimeOffset.UtcNow;

        foreach (var assentoId in assentoIds.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
        {
            _assentos.Add(new ReservaAssento(reservaId, eventoId, assentoId));
        }
    }

    public bool EstaExpirada(DateTimeOffset agora) =>
        Status == StatusReserva.Reservada && ExpiraEm <= agora;

    public bool Confirmar(DateTimeOffset agora)
    {
        if (Status == StatusReserva.Confirmada)
            return true;

        if (Status != StatusReserva.Reservada)
            return false;

        Status = StatusReserva.Confirmada;
        AtualizadaEm = agora;
        return true;
    }

    public bool Recusar(DateTimeOffset agora)
    {
        if (Status == StatusReserva.Recusada || Status == StatusReserva.Cancelada)
            return true;

        if (Status != StatusReserva.Reservada)
            return false;

        Status = StatusReserva.Recusada;
        AtualizadaEm = agora;
        return true;
    }

    public bool Expirar(DateTimeOffset agora)
    {
        if (Status != StatusReserva.Reservada)
            return false;

        Status = StatusReserva.Expirada;
        AtualizadaEm = agora;
        return true;
    }
}

public sealed class ReservaAssento
{
    public string ReservaId { get; private set; } = default!;
    public string EventoId { get; private set; } = default!;
    public string AssentoId { get; private set; } = default!;

    private ReservaAssento() { }

    public ReservaAssento(string reservaId, string eventoId, string assentoId)
    {
        ReservaId = reservaId;
        EventoId = eventoId;
        AssentoId = assentoId;
    }
}
