using Ingressos.ReservationService.Domain.Entities;
using Ingressos.ReservationService.Domain.Enums;
using Ingressos.ReservationService.Infrastructure.Caching;
using Ingressos.ReservationService.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ingressos.ReservationService.Tests;

public sealed class DomainAndInfraTests
{
    [Fact]
    public void Assento_NaoPermiteReservaDuplicada()
    {
        var assento = new Assento("E1", "ARENA-A-01-001", "A", 45000);

        Assert.True(assento.EstaDisponivel);
        assento.Reservar();
        Assert.Equal(StatusAssento.Reservado, assento.Status);
        Assert.Throws<InvalidOperationException>(() => assento.Reservar());
    }

    [Fact]
    public void Assento_LiberarRetornaParaDisponivelMasNaoDesfazVendaConfirmada()
    {
        var assento = new Assento("E1", "ARENA-A-01-002", "A", 45000);
        assento.Reservar();
        assento.Liberar();
        Assert.Equal(StatusAssento.Disponivel, assento.Status);

        assento.Reservar();
        assento.ConfirmarVenda();
        Assert.Equal(StatusAssento.Vendido, assento.Status);

        assento.Liberar();
        Assert.Equal(StatusAssento.Vendido, assento.Status);
    }

    [Fact]
    public void Reserva_TransicoesDeCicloDeVidaEExpiracao()
    {
        var expira = DateTimeOffset.UtcNow.AddSeconds(20);
        var reserva = new Reserva(
            "res-1",
            "E4",
            "U000001",
            ["VIP-SALA-01-002", "VIP-SALA-01-001", "VIP-SALA-01-001"],
            200000,
            expira,
            "R00001-r");

        Assert.Equal(2, reserva.Assentos.Count);
        Assert.Equal(["VIP-SALA-01-001", "VIP-SALA-01-002"], reserva.Assentos.Select(a => a.AssentoId).ToArray());
        Assert.False(reserva.EstaExpirada(expira.AddSeconds(-1)));
        Assert.True(reserva.EstaExpirada(expira.AddSeconds(1)));

        Assert.True(reserva.Expirar(expira.AddSeconds(1)));
        Assert.Equal(StatusReserva.Expirada, reserva.Status);
        Assert.False(reserva.Confirmar(expira.AddSeconds(2)));
    }

    [Fact]
    public void ConnectionStringHelper_NormalizaUriPostgresERedisDoRailway()
    {
        var pg = ConnectionStringHelper.NormalizePostgres(
            "postgresql://postgres:secret@postgres.railway.internal:5432/railway",
            "reservation_schema");

        Assert.Contains("Host=postgres.railway.internal", pg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Database=railway", pg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Search Path=reservation_schema,public", pg, StringComparison.OrdinalIgnoreCase);

        var redis = ConnectionStringHelper.NormalizeRedis("redis://default:mypass@redis.railway.internal:6379");
        Assert.Contains("redis.railway.internal:6379", redis);
        Assert.Contains("password=mypass", redis);
        Assert.DoesNotContain("user=default", redis);
    }

    [Fact]
    public async Task RedisSeatCacheService_SerializaLockLocalSemRedisAtivo()
    {
        var cache = new RedisSeatCacheService(NullLogger<RedisSeatCacheService>.Instance, redis: null);
        var concorrentesAtivos = 0;
        var picoConcorrencia = 0;

        var tasks = Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var handle = await cache.AcquireIdempotencyLockAsync("idem-key-1");
            var atual = Interlocked.Increment(ref concorrentesAtivos);
            picoConcorrencia = Math.Max(picoConcorrencia, atual);
            await Task.Delay(15);
            Interlocked.Decrement(ref concorrentesAtivos);
        });

        await Task.WhenAll(tasks);

        Assert.Equal(1, picoConcorrencia);
    }
}
