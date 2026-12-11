using System.Diagnostics;
using Ingressos.OrderSagaService.Api.Domain;
using Ingressos.OrderSagaService.Api.Infrastructure;
using Ingressos.PaymentService.Api.Domain;
using Ingressos.PaymentService.Api.Infrastructure;
using Ingressos.PaymentService.Api.Strategies;
using Xunit;

namespace Ingressos.OrderPayment.Tests;

public sealed class PaymentStrategyAndSagaTests
{
    private static PaymentStrategyResolver CreateResolver() =>
        new([
            new ApprovedPaymentStrategy(),
            new DeclinedPaymentStrategy(),
            new DelayedPaymentStrategy(),
            new NetworkErrorPaymentStrategy()
        ]);

    [Fact]
    public async Task Strategy_Aprovar_DeveRetornarAprovadoComCodigoAutorizacao()
    {
        var resolver = CreateResolver();
        var strategy = resolver.Resolve("aprovar");

        var res = await strategy.ProcessAsync(new PaymentExecutionContext("res-1", 45000, "pix", 0));

        Assert.True(res.Aprovado);
        Assert.NotNull(res.CodigoAutorizacao);
        Assert.StartsWith("AUTH-", res.CodigoAutorizacao);
    }

    [Fact]
    public async Task Strategy_Recusar_DeveRetornarRecusadoParaDispararCompensacao()
    {
        var resolver = CreateResolver();
        var strategy = resolver.Resolve("recusar");

        var res = await strategy.ProcessAsync(new PaymentExecutionContext("res-2", 45000, "pix", 0));

        Assert.False(res.Aprovado);
        Assert.Null(res.CodigoAutorizacao);
        Assert.False(string.IsNullOrWhiteSpace(res.Motivo));
    }

    [Fact]
    public async Task Strategy_Atrasar_DeveAguardarDelayConfiguradoEAprovar()
    {
        var resolver = CreateResolver();
        var strategy = resolver.Resolve("atrasar");

        var sw = Stopwatch.StartNew();
        var res = await strategy.ProcessAsync(new PaymentExecutionContext("res-3", 45000, "pix", 150));
        sw.Stop();

        Assert.True(res.Aprovado);
        Assert.True(sw.ElapsedMilliseconds >= 120, $"Esperava delay >= 120ms, obteve {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task Strategy_Erro_DeveLancarHttpRequestException()
    {
        var resolver = CreateResolver();
        var strategy = resolver.Resolve("erro");

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            strategy.ProcessAsync(new PaymentExecutionContext("res-4", 45000, "pix", 0)));
    }

    [Fact]
    public void PagamentoTransacao_Estornar_AlteraStatusParaEstornado()
    {
        var tx = new PagamentoTransacao(
            "pay-1", "res-1", "E4", 100000, "pix", "aprovar",
            StatusPagamento.Aprovado, "AUTH-12345678", null, "C001-p");

        tx.Estornar("compensacao_reserva_expirada");

        Assert.Equal(StatusPagamento.Estornado, tx.Status);
        Assert.Equal("compensacao_reserva_expirada", tx.Motivo);
    }

    [Fact]
    public void OrderSagaRecord_AtualizaEstadosCorretamente()
    {
        var saga = new OrderSagaRecord(
            "res-10", "E4", "U000001", 100000, "pix", "aprovar",
            EstadoOrderSaga.AguardandoConfirmacao, "C010-p", "AUTH-AAA");

        Assert.Equal("processando", saga.Estado.ToContractString());

        saga.AtualizarEstado(EstadoOrderSaga.Confirmada);
        Assert.Equal("confirmada", saga.Estado.ToContractString());

        saga.AtualizarEstado(EstadoOrderSaga.Recusada);
        Assert.Equal("recusada", saga.Estado.ToContractString());
    }

    [Fact]
    public async Task PaymentAndOrderLocks_SerializamRequisicoesParalelasParaMesmaChave()
    {
        var payLock = new PaymentIdempotencyCoordinator(redis: null);
        var orderLock = new OrderIdempotencyCoordinator(redis: null);

        var ativos = 0;
        var pico = 0;

        await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var h1 = await orderLock.AcquireLockAsync("idem-key-saga");
            await using var h2 = await payLock.AcquireLockAsync("idem-key-pay");
            var atual = Interlocked.Increment(ref ativos);
            pico = Math.Max(pico, atual);
            await Task.Delay(15);
            Interlocked.Decrement(ref ativos);
        }));

        Assert.Equal(1, pico);
    }
}
