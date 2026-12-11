namespace Ingressos.OrderSagaService.Api.Domain;

public enum EstadoOrderSaga
{
    AguardandoConfirmacao = 0,
    Confirmada = 1,
    Recusada = 2,
    Expirada = 3,
    Cancelada = 4
}

public static class EstadoOrderSagaExtensions
{
    public static string ToContractString(this EstadoOrderSaga estado) => estado switch
    {
        EstadoOrderSaga.AguardandoConfirmacao => "processando",
        EstadoOrderSaga.Confirmada => "confirmada",
        EstadoOrderSaga.Recusada => "recusada",
        EstadoOrderSaga.Expirada => "expirada",
        EstadoOrderSaga.Cancelada => "cancelada",
        _ => "cancelada"
    };
}

/// <summary>
/// Registro persistente de estado da SAGA Orquestrada para cada pedido/reserva.
/// </summary>
public sealed class OrderSagaRecord
{
    public string ReservaId { get; private set; } = default!;
    public string EventoId { get; private set; } = default!;
    public string UsuarioId { get; private set; } = default!;
    public int ValorTotalCentavos { get; private set; }
    public string Metodo { get; private set; } = "pix";
    public string Simulacao { get; private set; } = "aprovar";
    public EstadoOrderSaga Estado { get; private set; }
    public string? PaymentIdempotencyKey { get; private set; }
    public string? CodigoAutorizacao { get; private set; }
    public DateTimeOffset CriadoEm { get; private set; }
    public DateTimeOffset AtualizadoEm { get; private set; }

    private OrderSagaRecord() { }

    public OrderSagaRecord(
        string reservaId,
        string eventoId,
        string usuarioId,
        int valorTotalCentavos,
        string metodo,
        string simulacao,
        EstadoOrderSaga estado,
        string? paymentIdempotencyKey,
        string? codigoAutorizacao)
    {
        ReservaId = reservaId;
        EventoId = eventoId;
        UsuarioId = usuarioId;
        ValorTotalCentavos = valorTotalCentavos;
        Metodo = metodo;
        Simulacao = simulacao;
        Estado = estado;
        PaymentIdempotencyKey = paymentIdempotencyKey;
        CodigoAutorizacao = codigoAutorizacao;
        CriadoEm = DateTimeOffset.UtcNow;
        AtualizadoEm = CriadoEm;
    }

    public void AtualizarEstado(EstadoOrderSaga novoEstado, string? codigoAutorizacao = null)
    {
        Estado = novoEstado;
        if (codigoAutorizacao is not null)
            CodigoAutorizacao = codigoAutorizacao;
        AtualizadoEm = DateTimeOffset.UtcNow;
    }
}

public interface IOrderSagaRepository
{
    Task<OrderSagaRecord?> GetByReservaIdAsync(string reservaId, CancellationToken ct = default);
    Task<OrderSagaRecord?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);
    Task AddAsync(OrderSagaRecord saga, CancellationToken ct = default);
    Task ResetAsync(CancellationToken ct = default);
}

public interface IOrderUnitOfWork
{
    Task<int> CommitAsync(CancellationToken ct = default);
}
