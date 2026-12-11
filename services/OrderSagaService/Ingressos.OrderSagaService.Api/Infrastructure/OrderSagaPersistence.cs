using System.Collections.Concurrent;
using Ingressos.OrderSagaService.Api.Domain;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StackExchange.Redis;

namespace Ingressos.OrderSagaService.Api.Infrastructure;

public static class ConnectionStringHelper
{
    public static string NormalizePostgres(string rawConnectionString, string schema = "orders_schema")
    {
        if (string.IsNullOrWhiteSpace(rawConnectionString))
            throw new InvalidOperationException("String de conexao PostgreSQL nao configurada.");

        NpgsqlConnectionStringBuilder builder;

        if (rawConnectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            rawConnectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(rawConnectionString);
            var userInfo = uri.UserInfo.Split(':', 2);
            builder = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 5432,
                Username = Uri.UnescapeDataString(userInfo[0]),
                Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
                Database = uri.AbsolutePath.TrimStart('/')
            };
        }
        else
        {
            builder = new NpgsqlConnectionStringBuilder(rawConnectionString);
        }

        if (string.IsNullOrWhiteSpace(builder.SearchPath))
            builder.SearchPath = $"{schema},public";

        builder.Pooling = true;
        if (builder.MaxPoolSize == 100)
            builder.MaxPoolSize = 60;

        return builder.ConnectionString;
    }

    public static string NormalizeRedis(string rawRedisUrl)
    {
        if (string.IsNullOrWhiteSpace(rawRedisUrl))
            return "localhost:6379";

        if (!rawRedisUrl.StartsWith("redis://", StringComparison.OrdinalIgnoreCase) &&
            !rawRedisUrl.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase))
            return rawRedisUrl;

        var uri = new Uri(rawRedisUrl);
        var ssl = uri.Scheme.Equals("rediss", StringComparison.OrdinalIgnoreCase);
        var hostPort = $"{uri.Host}:{(uri.Port > 0 ? uri.Port : 6379)}";
        var options = new List<string> { hostPort, "abortConnect=false" };

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var userInfo = uri.UserInfo.Split(':', 2);
            if (userInfo.Length == 2)
            {
                if (!string.IsNullOrEmpty(userInfo[0]) && !userInfo[0].Equals("default", StringComparison.OrdinalIgnoreCase))
                    options.Add($"user={Uri.UnescapeDataString(userInfo[0])}");
                options.Add($"password={Uri.UnescapeDataString(userInfo[1])}");
            }
            else if (userInfo.Length == 1 && !string.IsNullOrEmpty(userInfo[0]))
            {
                options.Add($"password={Uri.UnescapeDataString(userInfo[0])}");
            }
        }

        if (ssl)
            options.Add("ssl=true");

        return string.Join(',', options);
    }
}

public sealed class OrderSagaDbContext : DbContext
{
    public const string Schema = "orders_schema";

    public OrderSagaDbContext(DbContextOptions<OrderSagaDbContext> options) : base(options) { }

    public DbSet<OrderSagaRecord> OrderSagas => Set<OrderSagaRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<OrderSagaRecord>(e =>
        {
            e.ToTable("order_sagas");
            e.HasKey(x => x.ReservaId);
            e.Property(x => x.ReservaId).HasColumnName("reserva_id").HasMaxLength(64);
            e.Property(x => x.EventoId).HasColumnName("evento_id").HasMaxLength(64).IsRequired();
            e.Property(x => x.UsuarioId).HasColumnName("usuario_id").HasMaxLength(64).IsRequired();
            e.Property(x => x.ValorTotalCentavos).HasColumnName("valor_total_centavos").IsRequired();
            e.Property(x => x.Metodo).HasColumnName("metodo").HasMaxLength(32).IsRequired();
            e.Property(x => x.Simulacao).HasColumnName("simulacao").HasMaxLength(32).IsRequired();
            e.Property(x => x.Estado).HasColumnName("estado").HasConversion<int>().IsRequired();
            e.Property(x => x.PaymentIdempotencyKey).HasColumnName("payment_idempotency_key").HasMaxLength(128);
            e.Property(x => x.CodigoAutorizacao).HasColumnName("codigo_autorizacao").HasMaxLength(64);
            e.Property(x => x.CriadoEm).HasColumnName("criado_em").IsRequired();
            e.Property(x => x.AtualizadoEm).HasColumnName("atualizado_em").IsRequired();

            e.HasIndex(x => x.PaymentIdempotencyKey)
                .IsUnique()
                .HasFilter("payment_idempotency_key IS NOT NULL")
                .HasDatabaseName("ux_order_sagas_idempotency_key");
        });

        // Tabelas MassTransit Transactional Outbox / Inbox no orders_schema.
        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}

public sealed class OrderSagaRepository : IOrderSagaRepository
{
    private readonly OrderSagaDbContext _context;

    public OrderSagaRepository(OrderSagaDbContext context) => _context = context;

    public Task<OrderSagaRecord?> GetByReservaIdAsync(string reservaId, CancellationToken ct = default) =>
        _context.OrderSagas.FirstOrDefaultAsync(x => x.ReservaId == reservaId, ct);

    public Task<OrderSagaRecord?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default) =>
        _context.OrderSagas.AsNoTracking().FirstOrDefaultAsync(x => x.PaymentIdempotencyKey == idempotencyKey, ct);

    public Task AddAsync(OrderSagaRecord saga, CancellationToken ct = default) =>
        _context.OrderSagas.AddAsync(saga, ct).AsTask();

    public Task ResetAsync(CancellationToken ct = default) =>
        _context.Database.ExecuteSqlRawAsync(
            """
            TRUNCATE TABLE orders_schema.order_sagas RESTART IDENTITY CASCADE;
            DO $$
            BEGIN
                IF to_regclass('orders_schema."OutboxMessage"') IS NOT NULL THEN
                    TRUNCATE TABLE orders_schema."OutboxMessage", orders_schema."OutboxState", orders_schema."InboxState" RESTART IDENTITY CASCADE;
                END IF;
            END $$;
            """,
            ct);
}

public sealed class OrderUnitOfWork : IOrderUnitOfWork
{
    private readonly OrderSagaDbContext _context;

    public OrderUnitOfWork(OrderSagaDbContext context) => _context = context;

    public Task<int> CommitAsync(CancellationToken ct = default) =>
        _context.SaveChangesAsync(ct);
}

/// <summary>
/// Coordena requisicoes paralelas com a mesma Idempotency-Key ou mesma ReservaId.
/// </summary>
public sealed class OrderIdempotencyCoordinator
{
    private readonly IConnectionMultiplexer? _redis;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _localLocks = new(StringComparer.Ordinal);

    public OrderIdempotencyCoordinator(IConnectionMultiplexer? redis = null) => _redis = redis;

    public async Task<IAsyncDisposable> AcquireLockAsync(string key, CancellationToken ct = default)
    {
        var sem = _localLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync(ct);

        IDatabase? db = null;
        if (_redis is { IsConnected: true })
        {
            try { db = _redis.GetDatabase(); } catch { db = null; }
        }

        if (db is null)
            return new Handle(sem, null, null, null);

        var lockKey = $"ingressos:order:lock:{key}";
        var token = Guid.NewGuid().ToString("N");
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);

        try
        {
            while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                if (await db.StringSetAsync(lockKey, token, TimeSpan.FromSeconds(15), When.NotExists))
                    return new Handle(sem, db, lockKey, token);

                await Task.Delay(15, ct);
            }
        }
        catch { }

        return new Handle(sem, null, null, null);
    }

    private sealed class Handle(SemaphoreSlim sem, IDatabase? db, string? lockKey, string? token) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (db is not null && lockKey is not null && token is not null)
                {
                    const string lua = "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end";
                    await db.ScriptEvaluateAsync(lua, [(RedisKey)lockKey], [(RedisValue)token]);
                }
            }
            catch { }
            finally { sem.Release(); }
        }
    }
}
