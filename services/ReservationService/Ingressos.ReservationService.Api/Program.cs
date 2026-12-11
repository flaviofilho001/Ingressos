using System.Threading.RateLimiting;
using Ingressos.ReservationService.Api.Application;
using Ingressos.ReservationService.Api.Endpoints;
using Ingressos.ReservationService.Domain.Repositories;
using Ingressos.ReservationService.Infrastructure.Caching;
using Ingressos.ReservationService.Infrastructure.Messaging;
using Ingressos.ReservationService.Infrastructure.Persistence;
using Ingressos.ReservationService.Infrastructure.Persistence.Repositories;
using Ingressos.ReservationService.Infrastructure.Workers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

// Permite payloads grandes em POST /_teste/carga (4.4 MB oficial ou 100+ MB escala nacional).
builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = 200 * 1024 * 1024;
});

builder.Services.AddDbContext<ReservationDbContext>((sp, opt) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var rawPg = cfg["DATABASE_URL"]
        ?? cfg.GetConnectionString("Database")
        ?? "Host=localhost;Port=5433;Database=ingressos_db;Username=ingressos_user;Password=ingressos_password";
    var schema = cfg["POSTGRES_SCHEMA"] ?? ReservationDbContext.Schema;
    var normalizedPg = ConnectionStringHelper.NormalizePostgres(rawPg, schema);

    opt.UseNpgsql(normalizedPg, npgsql =>
    {
        npgsql.MigrationsHistoryTable("__ef_migrations_history", schema);
    });
});

// Redis (opcional/resiliente: se indisponivel, degrada sem derrubar a API).
var rawRedis = builder.Configuration["REDIS_URL"]
    ?? builder.Configuration.GetConnectionString("Redis");

if (!string.IsNullOrWhiteSpace(rawRedis) &&
    !string.Equals(rawRedis, "disabled", StringComparison.OrdinalIgnoreCase))
{
    var normalizedRedis = ConnectionStringHelper.NormalizeRedis(rawRedis);
    builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    {
        var opts = ConfigurationOptions.Parse(normalizedRedis);
        opts.AbortOnConnectFail = false;
        opts.ConnectTimeout = 3000;
        opts.SyncTimeout = 3000;
        return ConnectionMultiplexer.Connect(opts);
    });
}

builder.Services.AddSingleton<RedisSeatCacheService>();
builder.Services.AddSingleton<ISeatCacheService>(sp => sp.GetRequiredService<RedisSeatCacheService>());
builder.Services.AddSingleton<ISeatCacheInvalidator>(sp => sp.GetRequiredService<RedisSeatCacheService>());

builder.Services.AddScoped<ISeatRepository, SeatRepository>();
builder.Services.AddScoped<IReservationRepository, ReservationRepository>();
builder.Services.AddScoped<IEventRepository, EventRepository>();
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IBulkLoadService, BulkLoadService>();
builder.Services.AddScoped<ReservationApplicationService>();

// MassTransit + RabbitMQ + EF Core Transactional Outbox
builder.Services.AddReservationMessaging(builder.Configuration);

// Worker de expiracao por TTL (1s)
if (!string.Equals(builder.Configuration["Workers:DisableExpiration"], "true", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHostedService<ReservationExpirationWorker>();
}

// Controle de admissao para cenarios de pico: devolve 503 (rejeicao controlada) em vez de timeout/500.
var maxConcurrency = int.TryParse(builder.Configuration["RateLimit:PermitLimit"], out var p) ? p : 500;
var queueLimit = int.TryParse(builder.Configuration["RateLimit:QueueLimit"], out var q) ? q : 1500;

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status503ServiceUnavailable;
    options.AddConcurrencyLimiter("api-concurrency", limiter =>
    {
        limiter.PermitLimit = maxConcurrency;
        limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        limiter.QueueLimit = queueLimit;
    });
});

var app = builder.Build();

// Inicializa schema e tabelas automaticamente no startup (local e Railway).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
    await DatabaseInitializer.EnsureInitializedAsync(db);
}

app.UseRateLimiter();
app.MapReservationEndpoints();

app.Run();

public partial class Program;
