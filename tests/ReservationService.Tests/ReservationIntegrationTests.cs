using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ingressos.Contracts.Commands;
using Ingressos.ReservationService.Api.Contracts;
using Ingressos.ReservationService.Infrastructure.Persistence;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Ingressos.ReservationService.Tests;

/// <summary>
/// Testes de integracao contra PostgreSQL real validando as invariantes do kit esd-carga-tickets:
/// corrida (exclusao mutua), idempotencia paralela (5x), expiracao por TTL e compensacao/confirmacao SAGA.
/// </summary>
public sealed class ReservationApiFactory : WebApplicationFactory<Program>
{
    private const string DefaultTestConn =
        "Host=localhost;Port=5432;Database=ingressos_db;Username=ingressos_user;Password=ingressos_password";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var pg = Environment.GetEnvironmentVariable("TEST_DATABASE_URL") ?? DefaultTestConn;

        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DATABASE_URL"] = pg,
                ["POSTGRES_SCHEMA"] = "reservation_schema",
                ["REDIS_URL"] = "disabled",
                ["Messaging:UseInMemory"] = "true",
                ["TEST_API_KEY"] = "kit-avaliacao",
                ["RateLimit:PermitLimit"] = "500",
                ["RateLimit:QueueLimit"] = "500"
            });
        });
    }
}

[CollectionDefinition("ReservationIntegration", DisableParallelization = true)]
public sealed class ReservationIntegrationCollection : ICollectionFixture<ReservationApiFactory>;

[Collection("ReservationIntegration")]
[Trait("Category", "Integration")]
public sealed class ReservationIntegrationTests
{
    private readonly ReservationApiFactory _factory;
    private readonly HttpClient _client;

    public ReservationIntegrationTests(ReservationApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Chave-Teste", "kit-avaliacao");
    }

    private async Task CarregarMassaBasicaAsync(int ttlSegundos = 20)
    {
        var payload = new CargaPayload(
            Config: new CargaConfig(ttlSegundos, 100),
            Locais:
            [
                new CargaLocal("VIP", "Sala VIP", [
                    new CargaSetor("SALA", 100000, [
                        "VIP-SALA-01-001", "VIP-SALA-01-002", "VIP-SALA-01-003", "VIP-SALA-01-004"
                    ])
                ])
            ],
            Eventos:
            [
                new CargaEvento("E4", "Encontro com a Banda", "VIP", DateTimeOffset.UtcNow.AddDays(5))
            ],
            Usuarios:
            [
                new CargaUsuario("U000001", "Ana Silva", "u000001@teste.ufpb.br"),
                new CargaUsuario("U000002", "Bruno Costa", "u000002@teste.ufpb.br")
            ]);

        var resp = await _client.PostAsJsonAsync("/_teste/carga", payload);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
    }

    [Fact]
    public async Task CenarioCorrida_30RequisicoesSimultaneasParaMesmoAssento_ExatamenteUmaSucesso()
    {
        await CarregarMassaBasicaAsync(ttlSegundos: 30);

        var tasks = Enumerable.Range(1, 30).Select(async i =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/reservas")
            {
                Content = JsonContent.Create(new CriarReservaRequest("E4", $"U{i:000000}", ["VIP-SALA-01-001"]))
            };
            req.Headers.Add("Idempotency-Key", $"CORRIDA-{i}-r");
            var res = await _client.SendAsync(req);
            return res.StatusCode;
        });

        var statuses = await Task.WhenAll(tasks);

        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(29, statuses.Count(s => s == HttpStatusCode.Conflict));
        Assert.Equal(0, statuses.Count(s => (int)s >= 500));
    }

    [Fact]
    public async Task CenarioIdempotenciaParalela_5ParalelasMais1Replay_TodasRetornamMesmaReservaSemConflito()
    {
        await CarregarMassaBasicaAsync(ttlSegundos: 30);

        const string chave = "IDEM-PARALELA-001-r";

        async Task<(HttpStatusCode Status, string? ReservaId)> EnviarAsync()
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/reservas")
            {
                Content = JsonContent.Create(new CriarReservaRequest("E4", "U000001", ["VIP-SALA-01-002"]))
            };
            req.Headers.Add("Idempotency-Key", chave);
            var res = await _client.SendAsync(req);
            var body = res.IsSuccessStatusCode
                ? await res.Content.ReadFromJsonAsync<ReservaResponse>()
                : null;
            return (res.StatusCode, body?.ReservaId);
        }

        var paralelas = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => EnviarAsync()));
        var replay = await EnviarAsync();
        var todas = paralelas.Append(replay).ToArray();

        Assert.DoesNotContain(todas, x => x.Status == HttpStatusCode.Conflict);
        Assert.All(todas, x => Assert.True(x.Status is HttpStatusCode.Created or HttpStatusCode.OK));

        var idsDistintos = todas.Select(x => x.ReservaId).Where(id => id is not null).Distinct().ToList();
        Assert.Single(idsDistintos);

        var vendas = await _client.GetFromJsonAsync<VendasTesteResponse>("/_teste/vendas?evento_id=E4");
        Assert.NotNull(vendas);
        Assert.Single(vendas!.Reservas);
    }

    [Fact]
    public async Task CenarioExpiracaoTtl_AposVencerReservaExpiraEAssentoVoltaADisponivel()
    {
        await CarregarMassaBasicaAsync(ttlSegundos: 2);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/reservas")
        {
            Content = JsonContent.Create(new CriarReservaRequest("E4", "U000001", ["VIP-SALA-01-003"]))
        };
        req.Headers.Add("Idempotency-Key", "EXPIRA-001-r");
        var createdResp = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, createdResp.StatusCode);
        var reserva = await createdResp.Content.ReadFromJsonAsync<ReservaResponse>();
        Assert.NotNull(reserva);

        // Aguarda TTL (2s) + margem para o worker de 1s
        await Task.Delay(TimeSpan.FromSeconds(3.5));

        var consulta = await _client.GetFromJsonAsync<ReservaResponse>($"/reservas/{reserva!.ReservaId}");
        Assert.NotNull(consulta);
        Assert.Equal("expirada", consulta!.Status);

        var lista = await _client.GetFromJsonAsync<ListarAssentosResponse>("/eventos/E4/assentos?setor=SALA");
        var assento = lista!.Assentos.Single(a => a.AssentoId == "VIP-SALA-01-003");
        Assert.Equal("disponivel", assento.Status);
    }

    [Fact]
    public async Task CenariosSaga_CompensacaoLiberaAssentoEConfirmacaoEfetivaVenda()
    {
        await CarregarMassaBasicaAsync(ttlSegundos: 30);

        // 1. Reserva A -> compensada via ReleaseSeatCommand
        using var reqA = new HttpRequestMessage(HttpMethod.Post, "/reservas")
        {
            Content = JsonContent.Create(new CriarReservaRequest("E4", "U000001", ["VIP-SALA-01-001"]))
        };
        reqA.Headers.Add("Idempotency-Key", "SAGA-COMP-r");
        var resA = await (await _client.SendAsync(reqA)).Content.ReadFromJsonAsync<ReservaResponse>();

        // 2. Reserva B -> confirmada via ConfirmSeatReservationCommand
        using var reqB = new HttpRequestMessage(HttpMethod.Post, "/reservas")
        {
            Content = JsonContent.Create(new CriarReservaRequest("E4", "U000002", ["VIP-SALA-01-004"]))
        };
        reqB.Headers.Add("Idempotency-Key", "SAGA-CONF-r");
        var resB = await (await _client.SendAsync(reqB)).Content.ReadFromJsonAsync<ReservaResponse>();

        using (var scope = _factory.Services.CreateScope())
        {
            var bus = scope.ServiceProvider.GetRequiredService<IBus>();
            await bus.Publish(new ReleaseSeatCommand(resA!.ReservaId, "pagamento_recusado"));
            await bus.Publish(new ConfirmSeatReservationCommand(resB!.ReservaId, "SAGA-CONF-p", 100000));
        }

        // Aguarda processamento assincrono dos consumidores MassTransit
        string? statusA = null;
        string? statusB = null;
        for (var i = 0; i < 30; i++)
        {
            await Task.Delay(150);
            statusA = (await _client.GetFromJsonAsync<ReservaResponse>($"/reservas/{resA!.ReservaId}"))?.Status;
            statusB = (await _client.GetFromJsonAsync<ReservaResponse>($"/reservas/{resB!.ReservaId}"))?.Status;
            if (statusA == "recusada" && statusB == "confirmada")
                break;
        }

        Assert.Equal("recusada", statusA);
        Assert.Equal("confirmada", statusB);

        var lista = await _client.GetFromJsonAsync<ListarAssentosResponse>("/eventos/E4/assentos?setor=SALA");
        Assert.Equal("disponivel", lista!.Assentos.Single(a => a.AssentoId == "VIP-SALA-01-001").Status);
        Assert.Equal("vendido", lista.Assentos.Single(a => a.AssentoId == "VIP-SALA-01-004").Status);

        var vendas = await _client.GetFromJsonAsync<VendasTesteResponse>("/_teste/vendas?evento_id=E4");
        Assert.Single(vendas!.Vendas);
        Assert.Equal("VIP-SALA-01-004", vendas.Vendas[0].AssentoId);
        Assert.Equal("U000002", vendas.Vendas[0].UsuarioId);
    }
}
