using Ingressos.ReservationService.Api.Application;
using Ingressos.ReservationService.Api.Contracts;
using Ingressos.ReservationService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Ingressos.ReservationService.Api.Endpoints;

public static class ReservationEndpointExtensions
{
    public static void MapReservationEndpoints(this WebApplication app)
    {
        // Healthcheck (Docker Compose + Railway)
        app.MapGet("/health", async (ReservationDbContext db, CancellationToken ct) =>
        {
            var canConnect = await db.Database.CanConnectAsync(ct);
            return canConnect
                ? Results.Ok(new { status = "healthy", service = "ReservationService" })
                : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        });

        // 1.1 Listar assentos de um setor (CONTRATO.md)
        app.MapGet("/eventos/{eventoId}/assentos", async (
            string eventoId,
            string? setor,
            ReservationApplicationService service,
            CancellationToken ct) =>
        {
            var res = await service.ListarAssentosAsync(eventoId, setor, ct);
            return res is null
                ? Results.NotFound(new { erro = "evento inexistente" })
                : Results.Ok(res);
        }).RequireRateLimiting("api-concurrency");

        // 1.2 Reservar assentos (CONTRATO.md)
        app.MapPost("/reservas", async (
            CriarReservaRequest request,
            HttpContext httpContext,
            ReservationApplicationService service,
            CancellationToken ct) =>
        {
            var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].FirstOrDefault();
            var result = await service.CriarReservaAsync(request, idempotencyKey, ct);

            return result.Outcome switch
            {
                CreateReservationOutcome.Created => Results.Created($"/reservas/{result.Response!.ReservaId}", result.Response),
                CreateReservationOutcome.IdempotentReplay => Results.Ok(result.Response),
                CreateReservationOutcome.EventNotFound => Results.NotFound(new { erro = result.Error }),
                CreateReservationOutcome.SeatUnavailable => Results.Conflict(new { erro = result.Error }),
                CreateReservationOutcome.BadRequest => Results.BadRequest(new { erro = result.Error }),
                _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
            };
        }).RequireRateLimiting("api-concurrency");

        // 1.4 Consultar reserva (CONTRATO.md)
        app.MapGet("/reservas/{reservaId}", async (
            string reservaId,
            ReservationApplicationService service,
            CancellationToken ct) =>
        {
            var res = await service.ConsultarReservaAsync(reservaId, ct);
            return res is null
                ? Results.NotFound(new { erro = "reserva inexistente" })
                : Results.Ok(res);
        }).RequireRateLimiting("api-concurrency");

        // Rotas internas para comunicacao com OrderSagaService e PaymentService (John)
        app.MapGet("/internal/reservas/{reservaId}", async (
            string reservaId,
            ReservationApplicationService service,
            CancellationToken ct) =>
        {
            var res = await service.ObterReservaInternaAsync(reservaId, ct);
            return res is null ? Results.NotFound(new { erro = "reserva inexistente" }) : Results.Ok(res);
        });

        app.MapGet("/internal/config", async (
            ReservationApplicationService service,
            CancellationToken ct) =>
        {
            var cfg = await service.ObterConfigAsync(ct);
            return Results.Ok(cfg);
        });

        app.MapPost("/internal/reservas/{reservaId}/confirmar", async (
            string reservaId,
            ReservationApplicationService service,
            CancellationToken ct) =>
        {
            var (found, confirmed, status, valorTotal) = await service.ConfirmarReservaInternaAsync(reservaId, ct);
            if (!found) return Results.NotFound(new { erro = "reserva inexistente" });
            if (!confirmed) return Results.Conflict(new { reserva_id = reservaId, status });
            return Results.Ok(new { reserva_id = reservaId, status, valor_total = valorTotal });
        });

        app.MapPost("/internal/reservas/{reservaId}/liberar", async (
            string reservaId,
            string? motivo,
            ReservationApplicationService service,
            CancellationToken ct) =>
        {
            var (found, status) = await service.LiberarReservaInternaAsync(reservaId, motivo ?? "pagamento_recusado", ct);
            if (!found) return Results.NotFound(new { erro = "reserva inexistente" });
            return Results.Ok(new { reserva_id = reservaId, status });
        });

        // 2. Rotas de teste do kit esd-carga-tickets (protegidas por X-Chave-Teste quando configurada)
        var testGroup = app.MapGroup("/_teste").AddEndpointFilter(async (ctx, next) =>
        {
            var expectedKey = ctx.HttpContext.RequestServices.GetRequiredService<IConfiguration>()["TEST_API_KEY"];
            if (!string.IsNullOrWhiteSpace(expectedKey))
            {
                var received = ctx.HttpContext.Request.Headers["X-Chave-Teste"].FirstOrDefault();
                if (!string.Equals(received, expectedKey, StringComparison.Ordinal))
                    return Results.Unauthorized();
            }

            return await next(ctx);
        });

        testGroup.MapPost("/reset", async (ReservationApplicationService service, CancellationToken ct) =>
        {
            await service.ResetTesteAsync(ct);
            return Results.Ok(new { ok = true });
        });

        testGroup.MapPost("/carga", async (
            HttpContext httpContext,
            CargaPayload payload,
            ReservationApplicationService service,
            CancellationToken ct) =>
        {
            var bodyFeature = httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodyFeature is { IsReadOnly: false })
                bodyFeature.MaxRequestBodySize = 200 * 1024 * 1024;

            await service.CarregarMassaTesteAsync(payload, ct);
            return Results.Created("/_teste/carga", new { ok = true });
        });

        testGroup.MapGet("/vendas", async (
            string evento_id,
            ReservationApplicationService service,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(evento_id))
                return Results.BadRequest(new { erro = "evento_id obrigatorio" });

            var res = await service.ObterVendasTesteAsync(evento_id, ct);
            return Results.Ok(res);
        });
    }
}
