using Ingressos.PaymentService.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ingressos.PaymentService.Api.Infrastructure;

public static class ConnectionStringHelper
{
    public static string NormalizePostgres(string rawConnectionString, string schema = "payments_schema")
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

public sealed class PaymentDbContext : DbContext
{
    public const string Schema = "payments_schema";

    public PaymentDbContext(DbContextOptions<PaymentDbContext> options) : base(options) { }

    public DbSet<PagamentoTransacao> Pagamentos => Set<PagamentoTransacao>();
    public DbSet<ConfiguracaoPagamento> Configuracoes => Set<ConfiguracaoPagamento>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<PagamentoTransacao>(e =>
        {
            e.ToTable("pagamentos");
            e.HasKey(x => x.PagamentoId);
            e.Property(x => x.PagamentoId).HasColumnName("pagamento_id").HasMaxLength(64);
            e.Property(x => x.ReservaId).HasColumnName("reserva_id").HasMaxLength(64).IsRequired();
            e.Property(x => x.EventoId).HasColumnName("evento_id").HasMaxLength(64).IsRequired();
            e.Property(x => x.ValorCentavos).HasColumnName("valor_centavos").IsRequired();
            e.Property(x => x.Metodo).HasColumnName("metodo").HasMaxLength(32).IsRequired();
            e.Property(x => x.Simulacao).HasColumnName("simulacao").HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasColumnName("status").HasConversion<int>().IsRequired();
            e.Property(x => x.CodigoAutorizacao).HasColumnName("codigo_autorizacao").HasMaxLength(64);
            e.Property(x => x.Motivo).HasColumnName("motivo").HasMaxLength(200);
            e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128);
            e.Property(x => x.CriadoEm).HasColumnName("criado_em").IsRequired();

            e.HasIndex(x => x.IdempotencyKey)
                .IsUnique()
                .HasFilter("idempotency_key IS NOT NULL")
                .HasDatabaseName("ux_pagamentos_idempotency_key");

            // Garante no nivel de banco que uma mesma reserva nunca tenha duas cobrancas aprovadas.
            e.HasIndex(x => x.ReservaId)
                .IsUnique()
                .HasFilter("status = 0")
                .HasDatabaseName("ux_pagamentos_reserva_aprovada");

            e.HasIndex(x => x.EventoId).HasDatabaseName("ix_pagamentos_evento_id");
        });

        modelBuilder.Entity<ConfiguracaoPagamento>(e =>
        {
            e.ToTable("configuracao_pagamento");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.AtrasoPagamentoMs).HasColumnName("atraso_pagamento_ms").IsRequired();
            e.Property(x => x.AtualizadoEm).HasColumnName("atualizado_em").IsRequired();
        });
    }
}

public sealed class PaymentRepository : IPaymentRepository
{
    private readonly PaymentDbContext _context;

    public PaymentRepository(PaymentDbContext context) => _context = context;

    public Task<PagamentoTransacao?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default) =>
        _context.Pagamentos.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == idempotencyKey, ct);

    public Task<PagamentoTransacao?> GetApprovedByReservaIdAsync(string reservaId, CancellationToken ct = default) =>
        _context.Pagamentos.FirstOrDefaultAsync(p => p.ReservaId == reservaId && p.Status == StatusPagamento.Aprovado, ct);

    public Task<PagamentoTransacao?> GetActiveByReservaIdAsync(string reservaId, CancellationToken ct = default) =>
        _context.Pagamentos.FirstOrDefaultAsync(
            p => p.ReservaId == reservaId && (p.Status == StatusPagamento.Autorizado || p.Status == StatusPagamento.Aprovado),
            ct);

    public async Task<IReadOnlyList<PagamentoTransacao>> GetApprovedByEventAsync(string eventoId, CancellationToken ct = default) =>
        await _context.Pagamentos
            .AsNoTracking()
            .Where(p => p.EventoId == eventoId && p.Status == StatusPagamento.Aprovado)
            .OrderBy(p => p.CriadoEm)
            .ToListAsync(ct);

    public async Task<int> GetAtrasoPagamentoMsAsync(CancellationToken ct = default)
    {
        var cfg = await _context.Configuracoes.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct);
        return cfg?.AtrasoPagamentoMs ?? 3000;
    }

    public async Task SetAtrasoPagamentoMsAsync(int atrasoMs, CancellationToken ct = default)
    {
        await _context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO payments_schema.configuracao_pagamento (id, atraso_pagamento_ms, atualizado_em)
            VALUES (1, {0}, NOW())
            ON CONFLICT (id) DO UPDATE
            SET atraso_pagamento_ms = EXCLUDED.atraso_pagamento_ms,
                atualizado_em = NOW();
            """,
            [atrasoMs],
            ct);
    }

    public Task AddAsync(PagamentoTransacao transacao, CancellationToken ct = default) =>
        _context.Pagamentos.AddAsync(transacao, ct).AsTask();

    public Task ResetAsync(CancellationToken ct = default) =>
        _context.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE payments_schema.pagamentos RESTART IDENTITY CASCADE;",
            ct);
}

public sealed class PaymentUnitOfWork : IUnitOfWork
{
    private readonly PaymentDbContext _context;

    public PaymentUnitOfWork(PaymentDbContext context) => _context = context;

    public Task<int> CommitAsync(CancellationToken ct = default) =>
        _context.SaveChangesAsync(ct);
}
