using System.Text.Json.Serialization;
using Ingressos.PaymentService.Api.Domain;
using Ingressos.PaymentService.Api.Infrastructure;
using Ingressos.PaymentService.Api.Strategies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<PaymentDbContext>((sp, opt) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var rawPg = cfg["DATABASE_URL"]
        ?? cfg.GetConnectionString("Database")
        ?? "Host=localhost;Port=5433;Database=ingressos_db;Username=ingressos_user;Password=ingressos_password";
    var schema = cfg["POSTGRES_SCHEMA"] ?? PaymentDbContext.Schema;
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

builder.Services.AddSingleton<PaymentIdempotencyCoordinator>();
builder.Services.AddScoped<IPaymentRepository, PaymentRepository>();
builder.Services.AddScoped<IUnitOfWork, PaymentUnitOfWork>();

// Registro das estrategias do Strategy Pattern (ADR 005)
builder.Services.AddSingleton<IPaymentStrategy, ApprovedPaymentStrategy>();
builder.Services.AddSingleton<IPaymentStrategy, DeclinedPaymentStrategy>();
builder.Services.AddSingleton<IPaymentStrategy, DelayedPaymentStrategy>();
builder.Services.AddSingleton<IPaymentStrategy, NetworkErrorPaymentStrategy>();
builder.Services.AddSingleton<IPaymentStrategyResolver, PaymentStrategyResolver>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
    await db.Database.ExecuteSqlRawAsync($"CREATE SCHEMA IF NOT EXISTS {PaymentDbContext.Schema};");
    var conn = (NpgsqlConnection)db.Database.GetDbConnection();
    if (conn.State != System.Data.ConnectionState.Open)
        await conn.OpenAsync();

    bool exists;
    await using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT to_regclass('payments_schema.pagamentos') IS NOT NULL;";
        exists = (bool)(await cmd.ExecuteScalarAsync() ?? false);
    }

    if (!exists)
    {
        var creator = db.Database.GetService<IRelationalDatabaseCreator>();
        await creator.CreateTablesAsync();
    }

    await db.Database.ExecuteSqlRawAsync(
        """
        INSERT INTO payments_schema.configuracao_pagamento (id, atraso_pagamento_ms, atualizado_em)
        VALUES (1, 3000, NOW())
        ON CONFLICT (id) DO NOTHING;
        """);
}

app.MapGet("/health", async (PaymentDbContext db, CancellationToken ct) =>
{
    var ok = await db.Database.CanConnectAsync(ct);
    return ok
        ? Results.Ok(new { status = "healthy", service = "PaymentService" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});

// Processamento interno chamado pelo OrderSagaService (usa Strategy Pattern + Idempotencia)
app.MapPost("/internal/pagamentos", async (
    ProcessarPagamentoRequest req,
    IPaymentRepository repo,
    IUnitOfWork uow,
    IPaymentStrategyResolver strategyResolver,
    PaymentIdempotencyCoordinator locks,
    PaymentDbContext db,
    CancellationToken ct) =>
{
    var lockKey = !string.IsNullOrWhiteSpace(req.IdempotencyKey) ? req.IdempotencyKey : req.ReservaId;
    await using var _ = await locks.AcquireLockAsync(lockKey, ct);

    if (!string.IsNullOrWhiteSpace(req.IdempotencyKey))
    {
        var existente = await repo.GetByIdempotencyKeyAsync(req.IdempotencyKey, ct);
        if (existente is not null)
        {
            var okExistente = existente.Status is StatusPagamento.Aprovado or StatusPagamento.Autorizado;
            return Results.Ok(new ProcessarPagamentoResponse(
                existente.PagamentoId,
                existente.ReservaId,
                okExistente,
                existente.ValorCentavos,
                existente.CodigoAutorizacao,
                existente.Motivo,
                Replay: true));
        }
    }

    var jaAtivo = await repo.GetActiveByReservaIdAsync(req.ReservaId, ct);
    if (jaAtivo is not null)
    {
        return Results.Ok(new ProcessarPagamentoResponse(
            jaAtivo.PagamentoId,
            jaAtivo.ReservaId,
            true,
            jaAtivo.ValorCentavos,
            jaAtivo.CodigoAutorizacao,
            null,
            Replay: true));
    }

    var atrasoMs = await repo.GetAtrasoPagamentoMsAsync(ct);
    var strategy = strategyResolver.Resolve(req.Simulacao);
    var exec = await strategy.ProcessAsync(
        new PaymentExecutionContext(req.ReservaId, req.ValorCentavos, req.Metodo ?? "pix", atrasoMs),
        ct);

    // Fase 1 da SAGA: registra como Autorizado (so vira Aprovado/capturado apos o ReservationService confirmar os assentos!)
    var transacao = new PagamentoTransacao(
        Guid.NewGuid().ToString("N"),
        req.ReservaId,
        req.EventoId,
        req.ValorCentavos,
        req.Metodo ?? "pix",
        strategy.Simulacao,
        exec.Aprovado ? StatusPagamento.Autorizado : StatusPagamento.Recusado,
        exec.CodigoAutorizacao,
        exec.Motivo,
        req.IdempotencyKey);

    try
    {
        await repo.AddAsync(transacao, ct);
        await uow.CommitAsync(ct);
    }
    catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
    {
        db.ChangeTracker.Clear();
        var dup = !string.IsNullOrWhiteSpace(req.IdempotencyKey)
            ? await repo.GetByIdempotencyKeyAsync(req.IdempotencyKey, ct)
            : await repo.GetActiveByReservaIdAsync(req.ReservaId, ct);

        if (dup is not null)
        {
            return Results.Ok(new ProcessarPagamentoResponse(
                dup.PagamentoId,
                dup.ReservaId,
                dup.Status is StatusPagamento.Aprovado or StatusPagamento.Autorizado,
                dup.ValorCentavos,
                dup.CodigoAutorizacao,
                dup.Motivo,
                Replay: true));
        }
        throw;
    }

    return Results.Ok(new ProcessarPagamentoResponse(
        transacao.PagamentoId,
        transacao.ReservaId,
        exec.Aprovado,
        transacao.ValorCentavos,
        exec.CodigoAutorizacao,
        exec.Motivo,
        Replay: false));
});

// Fase 2 da SAGA (Commit): captura a autorizacao apos o ReservationService confirmar os assentos
app.MapPost("/internal/pagamentos/{reservaId}/capturar", async (
    string reservaId,
    IPaymentRepository repo,
    IUnitOfWork uow,
    CancellationToken ct) =>
{
    var ativo = await repo.GetActiveByReservaIdAsync(reservaId, ct);
    if (ativo is null)
        return Results.NotFound(new { capturado = false });

    ativo.Capturar();
    await uow.CommitAsync(ct);
    return Results.Ok(new { capturado = true, pagamento_id = ativo.PagamentoId });
});

// Compensacao de estorno caso a reserva expire durante um pagamento atrasado
app.MapPost("/internal/pagamentos/{reservaId}/estornar", async (
    string reservaId,
    IPaymentRepository repo,
    IUnitOfWork uow,
    CancellationToken ct) =>
{
    var ativo = await repo.GetActiveByReservaIdAsync(reservaId, ct);
    if (ativo is null)
        return Results.Ok(new { estornado = false });

    ativo.Estornar("compensacao_reserva_expirada");
    await uow.CommitAsync(ct);
    return Results.Ok(new { estornado = true, pagamento_id = ativo.PagamentoId });
});

// Rotas de teste usadas pelo ApiGateway no kit esd-carga-tickets
var testGroup = app.MapGroup("/_teste");

testGroup.MapPost("/reset", async (IPaymentRepository repo, CancellationToken ct) =>
{
    await repo.ResetAsync(ct);
    return Results.Ok(new { ok = true });
});

testGroup.MapPost("/config", async (ConfigPagamentoRequest cfg, IPaymentRepository repo, CancellationToken ct) =>
{
    await repo.SetAtrasoPagamentoMsAsync(cfg.AtrasoPagamentoMs, ct);
    return Results.Ok(new { ok = true, atraso_pagamento_ms = cfg.AtrasoPagamentoMs });
});

testGroup.MapGet("/pagamentos", async (string evento_id, IPaymentRepository repo, CancellationToken ct) =>
{
    var aprovados = await repo.GetApprovedByEventAsync(evento_id, ct);
    var lista = aprovados.Select(p => new
    {
        reserva_id = p.ReservaId,
        valor = p.ValorCentavos,
        idempotency_key = p.IdempotencyKey
    });

    return Results.Ok(lista);
});

app.Run();

public sealed record ProcessarPagamentoRequest(
    [property: JsonPropertyName("reserva_id")] string ReservaId,
    [property: JsonPropertyName("evento_id")] string EventoId,
    [property: JsonPropertyName("valor_centavos")] int ValorCentavos,
    [property: JsonPropertyName("metodo")] string? Metodo,
    [property: JsonPropertyName("simulacao")] string? Simulacao,
    [property: JsonPropertyName("idempotency_key")] string? IdempotencyKey);

public sealed record ProcessarPagamentoResponse(
    [property: JsonPropertyName("pagamento_id")] string PagamentoId,
    [property: JsonPropertyName("reserva_id")] string ReservaId,
    [property: JsonPropertyName("aprovado")] bool Aprovado,
    [property: JsonPropertyName("valor_cobrado")] int ValorCobrado,
    [property: JsonPropertyName("codigo_autorizacao")] string? CodigoAutorizacao,
    [property: JsonPropertyName("motivo")] string? Motivo,
    [property: JsonPropertyName("replay")] bool Replay);

public sealed record ConfigPagamentoRequest(
    [property: JsonPropertyName("ttl_reserva_segundos")] int TtlReservaSegundos,
    [property: JsonPropertyName("atraso_pagamento_ms")] int AtrasoPagamentoMs);

public partial class Program;
