namespace Ingressos.PaymentService.Api.Strategies;

public sealed record PaymentExecutionContext(
    string ReservaId,
    int ValorCentavos,
    string Metodo,
    int AtrasoPagamentoMs);

public sealed record PaymentExecutionResult(
    bool Aprovado,
    string? CodigoAutorizacao,
    string? Motivo);

/// <summary>
/// Padrao Strategy (GoF - ADR 005) encapsulando os cenarios simulados de pagamento do contrato esd-carga-tickets.
/// </summary>
public interface IPaymentStrategy
{
    string Simulacao { get; }
    Task<PaymentExecutionResult> ProcessAsync(PaymentExecutionContext context, CancellationToken ct = default);
}

/// <summary>
/// Estrategia 'aprovar': aprova imediatamente com codigo de autorizacao.
/// </summary>
public sealed class ApprovedPaymentStrategy : IPaymentStrategy
{
    public string Simulacao => "aprovar";

    public Task<PaymentExecutionResult> ProcessAsync(PaymentExecutionContext context, CancellationToken ct = default)
    {
        var authCode = $"AUTH-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        return Task.FromResult(new PaymentExecutionResult(true, authCode, null));
    }
}

/// <summary>
/// Estrategia 'recusar': recusa a cobranca para disparar compensacao na SAGA.
/// </summary>
public sealed class DeclinedPaymentStrategy : IPaymentStrategy
{
    public string Simulacao => "recusar";

    public Task<PaymentExecutionResult> ProcessAsync(PaymentExecutionContext context, CancellationToken ct = default)
    {
        return Task.FromResult(new PaymentExecutionResult(false, null, "pagamento_recusado_operadora"));
    }
}

/// <summary>
/// Estrategia 'atrasar': aguarda atraso_pagamento_ms (configurado pela carga) e aprova conforme CONTRATO.md.
/// </summary>
public sealed class DelayedPaymentStrategy : IPaymentStrategy
{
    public string Simulacao => "atrasar";

    public async Task<PaymentExecutionResult> ProcessAsync(PaymentExecutionContext context, CancellationToken ct = default)
    {
        if (context.AtrasoPagamentoMs > 0)
            await Task.Delay(context.AtrasoPagamentoMs, ct);

        var authCode = $"AUTH-DELAY-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        return new PaymentExecutionResult(true, authCode, null);
    }
}

/// <summary>
/// Estrategia 'erro' (extra para demonstracoes): simula falha de rede transiente.
/// </summary>
public sealed class NetworkErrorPaymentStrategy : IPaymentStrategy
{
    public string Simulacao => "erro";

    public Task<PaymentExecutionResult> ProcessAsync(PaymentExecutionContext context, CancellationToken ct = default)
    {
        throw new HttpRequestException("Erro transiente simulado no gateway de pagamento.");
    }
}

public interface IPaymentStrategyResolver
{
    IPaymentStrategy Resolve(string? simulacao);
}

public sealed class PaymentStrategyResolver : IPaymentStrategyResolver
{
    private readonly IReadOnlyDictionary<string, IPaymentStrategy> _strategies;

    public PaymentStrategyResolver(IEnumerable<IPaymentStrategy> strategies)
    {
        _strategies = strategies.ToDictionary(s => s.Simulacao, StringComparer.OrdinalIgnoreCase);
    }

    public IPaymentStrategy Resolve(string? simulacao)
    {
        var key = string.IsNullOrWhiteSpace(simulacao) ? "aprovar" : simulacao.Trim();
        if (_strategies.TryGetValue(key, out var strategy))
            return strategy;

        // Suporte a sinonimos em ingles caso venham do frontend ou testes
        return key.ToLowerInvariant() switch
        {
            "approved" or "success" => _strategies["aprovar"],
            "declined" or "fail" => _strategies["recusar"],
            "delay" or "timeout" => _strategies["atrasar"],
            _ => _strategies["aprovar"]
        };
    }
}
