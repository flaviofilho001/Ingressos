using System.Net;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Ingressos.OrderSagaService.Api.Domain;
using Ingressos.OrderSagaService.Api.Infrastructure;
using Ingressos.OrderSagaService.Api.Saga;
using MassTransit;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<OrderSagaDbContext>((sp, opt) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var rawPg = cfg["DATABASE_URL"]
        ?? cfg.GetConnectionString("Database")
        ?? "Host=localhost;Port=5433;Database=ingressos_db;Username=ingressos_user;Password=ingressos_password";
    var schema = cfg["POSTGRES_SCHEMA"] ?? OrderSagaDbContext.Schema;
    var normalized = ConnectionStringHelper.NormalizePostgres(rawPg, schema);

    opt.UseNpgsql(normalized, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", schema));
});

var rawRedis = builder.Configuration["REDIS_URL"] ?? builder.Configuration.GetConnectionString("Redis");
if (!string.IsNullOrWhiteSpace(rawRedis) && !string.Equals(rawRedis, "disabled", StringComparison.OrdinalIgnoreCase))
{
    var normalizedRedis = ConnectionStringHelper.NormalizeRedis(rawRedis);
    builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    {
        var opts = ConfigurationOptions.Parse(normalizedRedis);
        opts.AbortOnConnectFail = false;
        opts.ConnectTimeout = 3000;
        return ConnectionMultiplexer.Connect(opts);
    });
}

builder.Services.AddSingleton<OrderIdempotencyCoordinator>();
builder.Services.AddSingleton<SagaCompletionWaiter>();
builder.Services.AddScoped<IOrderSagaRepository, OrderSagaRepository>();
builder.Services.AddScoped<IOrderUnitOfWork, OrderUnitOfWork>();
builder.Services.AddHttpClient("internal", c => c.Timeout = TimeSpan.FromSeconds(25))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        MaxConnectionsPerServer = 256,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    });

builder.Services.AddMassTransit(x =>
{
    x.SetKebabCaseEndpointNameFormatter();
    x.AddConsumer<SeatReservationConfirmedConsumer>();
    x.AddConsumer<SeatReleasedConsumer>();
    x.AddConsumer<SeatReservationExpiredConsumer>();

    var useInMemory = string.Equals(builder.Configuration["Messaging:UseInMemory"], "true", StringComparison.OrdinalIgnoreCase);
    if (useInMemory)
    {
        x.UsingInMemory((context, cfg) => cfg.ConfigureEndpoints(context));
    }
    else
    {
        x.UsingRabbitMq((context, cfg) =>
        {
            var rabbitUrl = builder.Configuration["RABBITMQ_URL"] ?? builder.Configuration["RabbitMQ:Url"];
            if (!string.IsNullOrWhiteSpace(rabbitUrl))
            {
                cfg.Host(new Uri(rabbitUrl));
            }
            else
            {
                var host = builder.Configuration["RabbitMQ:Host"] ?? "localhost";
                var vhost = builder.Configuration["RabbitMQ:VirtualHost"] ?? "/";
                var user = builder.Configuration["RabbitMQ:User"] ?? "guest";
                var pass = builder.Configuration["RabbitMQ:Password"] ?? "guest";
                cfg.Host(host, vhost, h =>
                {
                    h.Username(user);
                    h.Password(pass);
                });
            }

            cfg.ConfigureEndpoints(context);
        });
    }
});

var maxConcurrency = int.TryParse(builder.Configuration["RateLimit:PermitLimit"], out var p) ? p : 500;
var queueLimit = int.TryParse(builder.Configuration["RateLimit:QueueLimit"], out var q) ? q : 1500;
builder.Services.AddRateLimiter(opt =>
{
    opt.RejectionStatusCode = StatusCodes.Status503ServiceUnavailable;
    opt.AddConcurrencyLimiter("saga-concurrency", l =>
    {
        l.PermitLimit = maxConcurrency;
        l.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        l.QueueLimit = queueLimit;
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>();
    await db.Database.ExecuteSqlRawAsync($"CREATE SCHEMA IF NOT EXISTS {OrderSagaDbContext.Schema};");
    var conn = (NpgsqlConnection)db.Database.GetDbConnection();
    if (conn.State != System.Data.ConnectionState.Open)
        await conn.OpenAsync();

    bool exists;
    await using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT to_regclass('orders_schema.order_sagas') IS NOT NULL;";
        exists = (bool)(await cmd.ExecuteScalarAsync() ?? false);
    }

    if (!exists)
    {
        var creator = db.Database.GetService<IRelationalDatabaseCreator>();
        await creator.CreateTablesAsync();
    }
}

app.UseRateLimiter();

app.MapGet("/health", async (OrderSagaDbContext db, CancellationToken ct) =>
{
    var ok = await db.Database.CanConnectAsync(ct);
    return ok
        ? Results.Ok(new { status = "healthy", service = "OrderSagaService" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});

// 1.3 Pagar reserva (CONTRATO.md) — SAGA Orquestrada em 2 Fases:
//   Fase 1: Autorizar pagamento (Strategy Pattern)
//   Fase 2A (Recusado): Compensacao -> Liberar assento no ReservationService (+ Outbox SeatReleasedEvent) -> 402
//   Fase 2B (Autorizado): Confirmar assento no ReservationService (+ Outbox SeatReservationConfirmedEvent)
//       -> Se Confirmado: Capturar pagamento no PaymentService -> 200 OK
//       -> Se Expirado (409): Compensacao -> Estornar autorizacao no PaymentService -> 409 Conflict
app.MapPost("/reservas/{reservaId}/pagamento", async (
    string reservaId,
    PagarReservaRequest req,
    HttpContext httpContext,
    IOrderSagaRepository repo,
    IOrderUnitOfWork uow,
    IHttpClientFactory httpFactory,
    OrderIdempotencyCoordinator locks,
    OrderSagaDbContext dbContext,
    IConfiguration config,
    CancellationToken ct) =>
{
    var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].FirstOrDefault();
    var reservationUrl = (config["Services:ReservationUrl"] ?? "http://reservation-service:8080").TrimEnd('/');
    var paymentUrl = (config["Services:PaymentUrl"] ?? "http://payment-service:8080").TrimEnd('/');

    // Serializa chamadas paralelas para a mesma reserva (ex.: 5x paralelo no cenario idempotencia)
    await using var _ = await locks.AcquireLockAsync(reservaId, ct);

    // 1. Checa idempotencia por chave ou por reserva ja processada
    OrderSagaRecord? existente = !string.IsNullOrWhiteSpace(idempotencyKey)
        ? await repo.GetByIdempotencyKeyAsync(idempotencyKey, ct)
        : null;
    existente ??= await repo.GetByReservaIdAsync(reservaId, ct);

    if (existente is not null)
        return MapExistingSagaResult(existente);

    var client = httpFactory.CreateClient("internal");

    // 2. Consulta estado atual da reserva no ReservationService
    using var reservaResp = await client.GetAsync($"{reservationUrl}/internal/reservas/{Uri.EscapeDataString(reservaId)}", ct);
    if (reservaResp.StatusCode == HttpStatusCode.NotFound)
        return Results.NotFound(new { erro = "reserva inexistente" });

    if (!reservaResp.IsSuccessStatusCode)
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    var reserva = await reservaResp.Content.ReadFromJsonAsync<ReservaInternaDto>(cancellationToken: ct);
    if (reserva is null)
        return Results.NotFound(new { erro = "reserva inexistente" });

    if (string.Equals(reserva.Status, "confirmada", StringComparison.OrdinalIgnoreCase))
        return Results.Ok(new { reserva_id = reservaId, status = "confirmada", valor_cobrado = reserva.ValorTotal });

    if (!string.Equals(reserva.Status, "reservada", StringComparison.OrdinalIgnoreCase))
        return Results.Conflict(new { reserva_id = reservaId, status = reserva.Status });

    var metodo = string.IsNullOrWhiteSpace(req.Metodo) ? "pix" : req.Metodo;
    var simulacao = string.IsNullOrWhiteSpace(req.Simulacao) ? "aprovar" : req.Simulacao;

    // 3. Fase 1 — Autoriza pagamento via Strategy Pattern no PaymentService
    using var payHttpResp = await client.PostAsJsonAsync(
        $"{paymentUrl}/internal/pagamentos",
        new
        {
            reserva_id = reservaId,
            evento_id = reserva.EventoId,
            valor_centavos = reserva.ValorTotal,
            metodo,
            simulacao,
            idempotency_key = idempotencyKey
        },
        ct);

    if (!payHttpResp.IsSuccessStatusCode)
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    var payResult = await payHttpResp.Content.ReadFromJsonAsync<PaymentServiceResponseDto>(cancellationToken: ct);
    if (payResult is null)
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    // 4A. COMPENSACAO SAGA (pagamento recusado -> libera assento imediatamente + Outbox)
    if (!payResult.Aprovado)
    {
        var motivo = Uri.EscapeDataString(payResult.Motivo ?? "pagamento_recusado");
        using var releaseResp = await client.PostAsync(
            $"{reservationUrl}/internal/reservas/{Uri.EscapeDataString(reservaId)}/liberar?motivo={motivo}",
            null,
            CancellationToken.None);

        if (!releaseResp.IsSuccessStatusCode)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        await SalvarEstadoSagaSeguroAsync(
            repo, uow, dbContext,
            new OrderSagaRecord(
                reservaId, reserva.EventoId, reserva.UsuarioId, reserva.ValorTotal,
                metodo, simulacao, EstadoOrderSaga.Recusada, idempotencyKey, null),
            CancellationToken.None);

        return Results.Json(new { reserva_id = reservaId, status = "recusada" }, statusCode: StatusCodes.Status402PaymentRequired);
    }

    // 4B. Fase 2 — Confirma assento atomicamente no ReservationService (+ Outbox SeatReservationConfirmedEvent)
    using var confirmResp = await client.PostAsync(
        $"{reservationUrl}/internal/reservas/{Uri.EscapeDataString(reservaId)}/confirmar",
        null,
        CancellationToken.None);

    if (confirmResp.StatusCode == HttpStatusCode.Conflict || confirmResp.StatusCode == HttpStatusCode.NotFound)
    {
        // COMPENSACAO SAGA: reserva expirou durante pagamento (ex.: delay de 3s) -> estorna autorizacao!
        using var _estorno = await client.PostAsync(
            $"{paymentUrl}/internal/pagamentos/{Uri.EscapeDataString(reservaId)}/estornar",
            null,
            CancellationToken.None);

        await SalvarEstadoSagaSeguroAsync(
            repo, uow, dbContext,
            new OrderSagaRecord(
                reservaId, reserva.EventoId, reserva.UsuarioId, reserva.ValorTotal,
                metodo, simulacao, EstadoOrderSaga.Expirada, idempotencyKey, null),
            CancellationToken.None);

        return Results.Conflict(new { reserva_id = reservaId, status = "expirada" });
    }

    if (!confirmResp.IsSuccessStatusCode)
    {
        using var _estorno = await client.PostAsync(
            $"{paymentUrl}/internal/pagamentos/{Uri.EscapeDataString(reservaId)}/estornar",
            null,
            CancellationToken.None);
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    // 4C. Fase 2 Commit — Captura o pagamento (agora aparece em pagamentos_aprovados!)
    using var captureResp = await client.PostAsync(
        $"{paymentUrl}/internal/pagamentos/{Uri.EscapeDataString(reservaId)}/capturar",
        null,
        CancellationToken.None);

    if (!captureResp.IsSuccessStatusCode)
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    await SalvarEstadoSagaSeguroAsync(
        repo, uow, dbContext,
        new OrderSagaRecord(
            reservaId, reserva.EventoId, reserva.UsuarioId, reserva.ValorTotal,
            metodo, simulacao, EstadoOrderSaga.Confirmada, idempotencyKey, payResult.CodigoAutorizacao),
        CancellationToken.None);

    return Results.Ok(new
    {
        reserva_id = reservaId,
        status = "confirmada",
        valor_cobrado = reserva.ValorTotal
    });
}).RequireRateLimiting("saga-concurrency");

app.MapPost("/_teste/reset", async (IOrderSagaRepository repo, CancellationToken ct) =>
{
    await repo.ResetAsync(ct);
    return Results.Ok(new { ok = true });
});

app.Run();

static async Task SalvarEstadoSagaSeguroAsync(
    IOrderSagaRepository repo,
    IOrderUnitOfWork uow,
    OrderSagaDbContext dbContext,
    OrderSagaRecord novo,
    CancellationToken ct)
{
    try
    {
        await repo.AddAsync(novo, ct);
        await uow.CommitAsync(ct);
    }
    catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
    {
        dbContext.ChangeTracker.Clear();
    }
}

static IResult MapExistingSagaResult(OrderSagaRecord saga) => saga.Estado switch
{
    EstadoOrderSaga.Confirmada => Results.Ok(new
    {
        reserva_id = saga.ReservaId,
        status = "confirmada",
        valor_cobrado = saga.ValorTotalCentavos
    }),
    EstadoOrderSaga.Recusada or EstadoOrderSaga.Cancelada => Results.Json(
        new { reserva_id = saga.ReservaId, status = "recusada" },
        statusCode: StatusCodes.Status402PaymentRequired),
    EstadoOrderSaga.Expirada => Results.Conflict(new { reserva_id = saga.ReservaId, status = "expirada" }),
    _ => Results.Accepted($"/reservas/{saga.ReservaId}", new { reserva_id = saga.ReservaId, status = "processando" })
};

public sealed record PagarReservaRequest(
    [property: JsonPropertyName("metodo")] string? Metodo,
    [property: JsonPropertyName("simulacao")] string? Simulacao);

public sealed record ReservaInternaDto(
    [property: JsonPropertyName("reserva_id")] string ReservaId,
    [property: JsonPropertyName("evento_id")] string EventoId,
    [property: JsonPropertyName("usuario_id")] string UsuarioId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("valor_total")] int ValorTotal,
    [property: JsonPropertyName("expira_em")] DateTimeOffset ExpiraEm);

public sealed record PaymentServiceResponseDto(
    [property: JsonPropertyName("pagamento_id")] string PagamentoId,
    [property: JsonPropertyName("reserva_id")] string ReservaId,
    [property: JsonPropertyName("aprovado")] bool Aprovado,
    [property: JsonPropertyName("valor_cobrado")] int ValorCobrado,
    [property: JsonPropertyName("codigo_autorizacao")] string? CodigoAutorizacao,
    [property: JsonPropertyName("motivo")] string? Motivo,
    [property: JsonPropertyName("replay")] bool Replay);

public partial class Program;
