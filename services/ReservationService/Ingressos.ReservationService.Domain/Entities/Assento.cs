using Ingressos.ReservationService.Domain.Enums;

namespace Ingressos.ReservationService.Domain.Entities;

/// <summary>
/// Representa um assento especifico dentro de um evento.
/// Chave primaria composta: (EventoId, AssentoId).
/// </summary>
public sealed class Assento
{
    public string EventoId { get; private set; } = default!;
    public string AssentoId { get; private set; } = default!;
    public string Setor { get; private set; } = default!;
    public int PrecoCentavos { get; private set; }
    public StatusAssento Status { get; private set; } = StatusAssento.Disponivel;

    private Assento() { }

    public Assento(string eventoId, string assentoId, string setor, int precoCentavos)
    {
        EventoId = eventoId;
        AssentoId = assentoId;
        Setor = setor;
        PrecoCentavos = precoCentavos;
        Status = StatusAssento.Disponivel;
    }

    public bool EstaDisponivel => Status == StatusAssento.Disponivel;

    public void Reservar()
    {
        if (Status != StatusAssento.Disponivel)
            throw new InvalidOperationException($"Assento {AssentoId} no evento {EventoId} nao esta disponivel (atual: {Status}).");

        Status = StatusAssento.Reservado;
    }

    public void ConfirmarVenda()
    {
        if (Status == StatusAssento.Vendido)
            return;

        if (Status != StatusAssento.Reservado)
            throw new InvalidOperationException($"Assento {AssentoId} no evento {EventoId} nao pode ser vendido a partir do estado {Status}.");

        Status = StatusAssento.Vendido;
    }

    public void Liberar()
    {
        if (Status == StatusAssento.Vendido)
            return;

        Status = StatusAssento.Disponivel;
    }
}
