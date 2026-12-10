using Ingressos.ReservationService.Domain.Entities;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Ingressos.ReservationService.Infrastructure.Persistence;

public sealed class ReservationDbContext : DbContext
{
    public const string Schema = "reservation_schema";

    public ReservationDbContext(DbContextOptions<ReservationDbContext> options) : base(options)
    {
    }

    public DbSet<Local> Locais => Set<Local>();
    public DbSet<Evento> Eventos => Set<Evento>();
    public DbSet<Usuario> Usuarios => Set<Usuario>();
    public DbSet<Assento> Assentos => Set<Assento>();
    public DbSet<Reserva> Reservas => Set<Reserva>();
    public DbSet<ReservaAssento> ReservaAssentos => Set<ReservaAssento>();
    public DbSet<ConfiguracaoSistema> Configuracoes => Set<ConfiguracaoSistema>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Local>(e =>
        {
            e.ToTable("locais");
            e.HasKey(x => x.LocalId);
            e.Property(x => x.LocalId).HasColumnName("local_id").HasMaxLength(64);
            e.Property(x => x.Nome).HasColumnName("nome").HasMaxLength(200).IsRequired();
        });

        modelBuilder.Entity<Evento>(e =>
        {
            e.ToTable("eventos");
            e.HasKey(x => x.EventoId);
            e.Property(x => x.EventoId).HasColumnName("evento_id").HasMaxLength(64);
            e.Property(x => x.Nome).HasColumnName("nome").HasMaxLength(200).IsRequired();
            e.Property(x => x.LocalId).HasColumnName("local_id").HasMaxLength(64).IsRequired();
            e.Property(x => x.Data).HasColumnName("data").IsRequired();
        });

        modelBuilder.Entity<Usuario>(e =>
        {
            e.ToTable("usuarios");
            e.HasKey(x => x.UsuarioId);
            e.Property(x => x.UsuarioId).HasColumnName("usuario_id").HasMaxLength(64);
            e.Property(x => x.Nome).HasColumnName("nome").HasMaxLength(200).IsRequired();
            e.Property(x => x.Email).HasColumnName("email").HasMaxLength(255).IsRequired();
        });

        modelBuilder.Entity<Assento>(e =>
        {
            e.ToTable("assentos");
            e.HasKey(x => new { x.EventoId, x.AssentoId });
            e.Property(x => x.EventoId).HasColumnName("evento_id").HasMaxLength(64);
            e.Property(x => x.AssentoId).HasColumnName("assento_id").HasMaxLength(64);
            e.Property(x => x.Setor).HasColumnName("setor").HasMaxLength(64).IsRequired();
            e.Property(x => x.PrecoCentavos).HasColumnName("preco_centavos").IsRequired();
            e.Property(x => x.Status).HasColumnName("status").HasConversion<int>().IsRequired();
            e.HasIndex(x => new { x.EventoId, x.Setor }).HasDatabaseName("ix_assentos_evento_setor");
        });

        modelBuilder.Entity<Reserva>(e =>
        {
            e.ToTable("reservas");
            e.HasKey(x => x.ReservaId);
            e.Property(x => x.ReservaId).HasColumnName("reserva_id").HasMaxLength(64);
            e.Property(x => x.EventoId).HasColumnName("evento_id").HasMaxLength(64).IsRequired();
            e.Property(x => x.UsuarioId).HasColumnName("usuario_id").HasMaxLength(64).IsRequired();
            e.Property(x => x.Status).HasColumnName("status").HasConversion<int>().IsRequired();
            e.Property(x => x.ValorTotalCentavos).HasColumnName("valor_total_centavos").IsRequired();
            e.Property(x => x.ExpiraEm).HasColumnName("expira_em").IsRequired();
            e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128);
            e.Property(x => x.CriadaEm).HasColumnName("criada_em").IsRequired();
            e.Property(x => x.AtualizadaEm).HasColumnName("atualizada_em");

            e.HasIndex(x => x.IdempotencyKey)
                .IsUnique()
                .HasFilter("idempotency_key IS NOT NULL")
                .HasDatabaseName("ux_reservas_idempotency_key");

            e.HasIndex(x => new { x.Status, x.ExpiraEm })
                .HasDatabaseName("ix_reservas_status_expira_em");

            e.HasIndex(x => x.EventoId)
                .HasDatabaseName("ix_reservas_evento_id");

            e.HasMany(x => x.Assentos)
                .WithOne()
                .HasForeignKey(x => x.ReservaId)
                .OnDelete(DeleteBehavior.Cascade);

            e.Navigation(x => x.Assentos)
                .UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<ReservaAssento>(e =>
        {
            e.ToTable("reserva_assentos");
            e.HasKey(x => new { x.ReservaId, x.EventoId, x.AssentoId });
            e.Property(x => x.ReservaId).HasColumnName("reserva_id").HasMaxLength(64);
            e.Property(x => x.EventoId).HasColumnName("evento_id").HasMaxLength(64);
            e.Property(x => x.AssentoId).HasColumnName("assento_id").HasMaxLength(64);
            e.HasIndex(x => new { x.EventoId, x.AssentoId }).HasDatabaseName("ix_reserva_assentos_evento_assento");
        });

        modelBuilder.Entity<ConfiguracaoSistema>(e =>
        {
            e.ToTable("configuracao_sistema");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.TtlReservaSegundos).HasColumnName("ttl_reserva_segundos").IsRequired();
            e.Property(x => x.AtrasoPagamentoMs).HasColumnName("atraso_pagamento_ms").IsRequired();
            e.Property(x => x.AtualizadoEm).HasColumnName("atualizado_em").IsRequired();
        });

        // Tabelas do MassTransit Transactional Outbox / Inbox no mesmo schema transacional.
        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}
