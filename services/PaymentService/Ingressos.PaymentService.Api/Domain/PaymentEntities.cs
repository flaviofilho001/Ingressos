namespace Ingressos.PaymentService.Api.Domain;

public enum StatusPagamento
{
    Aprovado = 0,
    Recusado = 1,
    Estornado = 2,
    Autorizado = 3
}

public sealed class PagamentoTransacao
{
    public string PagamentoId { get; private set; } = default!;
    public string ReservaId { get; private set; } = default!;
    public string EventoId { get; private set; } = default!;
    public int ValorCentavos { get; private set; }
    public string Metodo { get; private set; } = "pix";
    public string Simulacao { get; private set; } = "aprovar";
    public StatusPagamento Status { get; private set; }
    public string? CodigoAutorizacao { get; private set; }
    public string? Motivo { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public DateTimeOffset CriadoEm { get; private set; }

    private PagamentoTransacao() { }

    public PagamentoTransacao(
        string pagamentoId,
        string reservaId,
        string eventoId,
        int valorCentavos,
        string metodo,
        string simulacao,
        StatusPagamento status,
        string? codigoAutorizacao,
        string? motivo,
        string? idempotencyKey)
    {
        PagamentoId = pagamentoId;
        ReservaId = reservaId;
        EventoId = eventoId;
        ValorCentavos = valorCentavos;
        Metodo = string.IsNullOrWhiteSpace(metodo) ? "pix" : metodo;
        Simulacao = string.IsNullOrWhiteSpace(simulacao) ? "aprovar" : simulacao;
        Status = status;
        CodigoAutorizacao = codigoAutorizacao;
        Motivo = motivo;
        IdempotencyKey = idempotencyKey;
        CriadoEm = DateTimeOffset.UtcNow;
    }

    public void Capturar()
    {
        if (Status == StatusPagamento.Autorizado)
            Status = StatusPagamento.Aprovado;
    }

    public void Estornar(string motivo)
    {
        Status = StatusPagamento.Estornado;
        Motivo = motivo;
    }
}

public sealed class ConfiguracaoPagamento
{
    public int Id { get; private set; } = 1;
    public int AtrasoPagamentoMs { get; private set; } = 3000;
    public DateTimeOffset AtualizadoEm { get; private set; } = DateTimeOffset.UtcNow;

    private ConfiguracaoPagamento() { }

    public ConfiguracaoPagamento(int atrasoPagamentoMs)
    {
        Id = 1;
        AtrasoPagamentoMs = atrasoPagamentoMs >= 0 ? atrasoPagamentoMs : 3000;
        AtualizadoEm = DateTimeOffset.UtcNow;
    }

    public void Atualizar(int atrasoPagamentoMs)
    {
        AtrasoPagamentoMs = atrasoPagamentoMs >= 0 ? atrasoPagamentoMs : 3000;
        AtualizadoEm = DateTimeOffset.UtcNow;
    }
}

public interface IPaymentRepository
{
    Task<PagamentoTransacao?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);
    Task<PagamentoTransacao?> GetApprovedByReservaIdAsync(string reservaId, CancellationToken ct = default);
    Task<PagamentoTransacao?> GetActiveByReservaIdAsync(string reservaId, CancellationToken ct = default);
    Task<IReadOnlyList<PagamentoTransacao>> GetApprovedByEventAsync(string eventoId, CancellationToken ct = default);
    Task<int> GetAtrasoPagamentoMsAsync(CancellationToken ct = default);
    Task SetAtrasoPagamentoMsAsync(int atrasoMs, CancellationToken ct = default);
    Task AddAsync(PagamentoTransacao transacao, CancellationToken ct = default);
    Task ResetAsync(CancellationToken ct = default);
}

public interface IUnitOfWork
{
    Task<int> CommitAsync(CancellationToken ct = default);
}
