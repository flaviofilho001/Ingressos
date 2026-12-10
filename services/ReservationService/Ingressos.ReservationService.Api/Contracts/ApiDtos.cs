using System.Text.Json.Serialization;

namespace Ingressos.ReservationService.Api.Contracts;

public sealed record AssentoResponse(
    [property: JsonPropertyName("assento_id")] string AssentoId,
    [property: JsonPropertyName("status")] string Status);

public sealed record ListarAssentosResponse(
    [property: JsonPropertyName("evento_id")] string EventoId,
    [property: JsonPropertyName("setor")] string? Setor,
    [property: JsonPropertyName("assentos")] IReadOnlyList<AssentoResponse> Assentos);

public sealed record CriarReservaRequest(
    [property: JsonPropertyName("evento_id")] string EventoId,
    [property: JsonPropertyName("usuario_id")] string UsuarioId,
    [property: JsonPropertyName("assento_ids")] List<string> AssentoIds);

public sealed record ReservaResponse(
    [property: JsonPropertyName("reserva_id")] string ReservaId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("valor_total")] int ValorTotal,
    [property: JsonPropertyName("expira_em")] DateTimeOffset ExpiraEm);

public sealed record ReservaInternaResponse(
    [property: JsonPropertyName("reserva_id")] string ReservaId,
    [property: JsonPropertyName("evento_id")] string EventoId,
    [property: JsonPropertyName("usuario_id")] string UsuarioId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("valor_total")] int ValorTotal,
    [property: JsonPropertyName("expira_em")] DateTimeOffset ExpiraEm,
    [property: JsonPropertyName("idempotency_key")] string? IdempotencyKey,
    [property: JsonPropertyName("assento_ids")] IReadOnlyList<string> AssentoIds);

public sealed record ConfiguracaoResponse(
    [property: JsonPropertyName("ttl_reserva_segundos")] int TtlReservaSegundos,
    [property: JsonPropertyName("atraso_pagamento_ms")] int AtrasoPagamentoMs);

public sealed record VendaTesteItem(
    [property: JsonPropertyName("reserva_id")] string ReservaId,
    [property: JsonPropertyName("assento_id")] string AssentoId,
    [property: JsonPropertyName("usuario_id")] string UsuarioId,
    [property: JsonPropertyName("idempotency_key")] string? IdempotencyKey);

public sealed record PagamentoAprovadoTesteItem(
    [property: JsonPropertyName("reserva_id")] string ReservaId,
    [property: JsonPropertyName("valor")] int Valor,
    [property: JsonPropertyName("idempotency_key")] string? IdempotencyKey);

public sealed record ReservaTesteItem(
    [property: JsonPropertyName("reserva_id")] string ReservaId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("assento_ids")] IReadOnlyList<string> AssentoIds,
    [property: JsonPropertyName("idempotency_key")] string? IdempotencyKey);

public sealed record VendasTesteResponse(
    [property: JsonPropertyName("evento_id")] string EventoId,
    [property: JsonPropertyName("vendas")] IReadOnlyList<VendaTesteItem> Vendas,
    [property: JsonPropertyName("pagamentos_aprovados")] IReadOnlyList<PagamentoAprovadoTesteItem> PagamentosAprovados,
    [property: JsonPropertyName("reservas")] IReadOnlyList<ReservaTesteItem> Reservas);
