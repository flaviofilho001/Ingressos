using Ingressos.Contracts.Events;
using Ingressos.ReservationService.Api.Contracts;
using Ingressos.ReservationService.Domain.Entities;
using Ingressos.ReservationService.Domain.Enums;
using Ingressos.ReservationService.Domain.Repositories;
using Ingressos.ReservationService.Infrastructure.Caching;
using Ingressos.ReservationService.Infrastructure.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ingressos.ReservationService.Api.Application;

public enum CreateReservationOutcome
{
    Created,
    IdempotentReplay,
    EventNotFound,
    SeatUnavailable,
    BadRequest
}

public sealed record CreateReservationResult(
    CreateReservationOutcome Outcome,
    ReservaResponse? Response = null,
    string? Error = null);

public sealed class ReservationApplicationService
{
    private readonly ISeatRepository _seats;
    private readonly IReservationRepository _reservations;
    private readonly IEventRepository _events;
    private readonly IUnitOfWork _uow;
    private readonly IBulkLoadService _bulkLoad;
    private readonly ISeatCacheService _cache;
    private readonly IPublishEndpoint _publishEndpoint;
    private readonly ReservationDbContext _dbContext;

    public ReservationApplicationService(
        ISeatRepository seats,
        IReservationRepository reservations,
        IEventRepository events,
        IUnitOfWork uow,
        IBulkLoadService bulkLoad,
        ISeatCacheService cache,
        IPublishEndpoint publishEndpoint,
        ReservationDbContext dbContext)
    {
        _seats = seats;
        _reservations = reservations;
        _events = events;
        _uow = uow;
        _bulkLoad = bulkLoad;
        _cache = cache;
        _publishEndpoint = publishEndpoint;
        _dbContext = dbContext;
    }

    public async Task<ListarAssentosResponse?> ListarAssentosAsync(string eventoId, string? setor, CancellationToken ct)
    {
        var cacheKey = await _cache.BuildSectorKeyAsync(eventoId, setor, ct);
        var cached = await _cache.GetJsonAsync<ListarAssentosResponse>(cacheKey, ct);
        if (cached is not null)
            return cached;

        if (!await _events.ExistsAsync(eventoId, ct))
            return null;

        await ExpirarVencidasDoEventoAsync(eventoId, ct);

        var assentos = await _seats.GetByEventAndSectorAsync(eventoId, setor, ct);
        var response = new ListarAssentosResponse(
            eventoId,
            setor,
            assentos.Select(a => new AssentoResponse(a.AssentoId, a.Status.ToContractString())).ToList());

        await _cache.SetJsonAsync(cacheKey, response, TimeSpan.FromSeconds(5), ct);
        return response;
    }

    public async Task<CreateReservationResult> CriarReservaAsync(
        CriarReservaRequest request,
        string? idempotencyKey,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.EventoId) ||
            string.IsNullOrWhiteSpace(request.UsuarioId) ||
            request.AssentoIds is null ||
            request.AssentoIds.Count == 0)
        {
            return new CreateReservationResult(CreateReservationOutcome.BadRequest, Error: "evento_id, usuario_id e assento_ids sao obrigatorios.");
        }

        // Caminho rapido de idempotencia no Redis antes de adquirir lock.
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var idemCacheKey = await _cache.BuildIdempotencyKeyAsync(idempotencyKey, ct);
            var cachedReserva = await _cache.GetJsonAsync<ReservaResponse>(idemCacheKey, ct);
            if (cachedReserva is not null)
                return new CreateReservationResult(CreateReservationOutcome.IdempotentReplay, cachedReserva);
        }

        await using var idemLock = !string.IsNullOrWhiteSpace(idempotencyKey)
            ? await _cache.AcquireIdempotencyLockAsync(idempotencyKey, ct)
            : null;

        // Re-verifica cache e banco apos adquirir lock (protege rajadas paralelas 5x com a mesma chave).
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var idemCacheKey = await _cache.BuildIdempotencyKeyAsync(idempotencyKey, ct);
            var cachedReserva = await _cache.GetJsonAsync<ReservaResponse>(idemCacheKey, ct);
            if (cachedReserva is not null)
                return new CreateReservationResult(CreateReservationOutcome.IdempotentReplay, cachedReserva);

            var existente = await _reservations.GetByIdempotencyKeyAsync(idempotencyKey, ct);
            if (existente is not null)
            {
                var replay = ToResponse(existente);
                await _cache.SetJsonAsync(idemCacheKey, replay, TimeSpan.FromMinutes(10), ct);
                return new CreateReservationResult(CreateReservationOutcome.IdempotentReplay, replay);
            }
        }

        if (!await _events.ExistsAsync(request.EventoId, ct))
            return new CreateReservationResult(CreateReservationOutcome.EventNotFound, Error: "evento inexistente");

        var assentosUnicos = request.AssentoIds
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        var config = await _events.GetConfigAsync(ct);
        HashSet<string>? setoresAfetados = null;

        try
        {
            var resultado = await _uow.ExecuteInTransactionAsync(async token =>
            {
                // Double-check de idempotencia dentro da transacao.
                if (!string.IsNullOrWhiteSpace(idempotencyKey))
                {
                    var existenteTx = await _reservations.GetByIdempotencyKeyAsync(idempotencyKey, token);
                    if (existenteTx is not null)
                        return new CreateReservationResult(CreateReservationOutcome.IdempotentReplay, ToResponse(existenteTx));
                }

                // Lock pessimista ordenado (ORDER BY assento_id FOR UPDATE) evita deadlock sob corrida.
                var assentos = await _seats.GetByIdsWithLockAsync(request.EventoId, assentosUnicos, token);
                if (assentos.Count != assentosUnicos.Count)
                    return new CreateReservationResult(CreateReservationOutcome.SeatUnavailable, Error: "assento inexistente ou indisponivel");

                var agora = DateTimeOffset.UtcNow;

                // Lazy expiration: se algum assento estiver 'reservado' por uma reserva ja vencida, expira na hora.
                if (assentos.Any(a => a.Status == StatusAssento.Reservado))
                {
                    await ExpirarReservasVencidasDosAssentosNaTxAsync(request.EventoId, assentos, agora, token);
                }

                // Regra tudo ou nada: se qualquer assento nao estiver disponivel, retorna 409.
                if (assentos.Any(a => !a.EstaDisponivel))
                    return new CreateReservationResult(CreateReservationOutcome.SeatUnavailable, Error: "assento indisponivel");

                var valorTotal = 0;
                foreach (var assento in assentos)
                {
                    assento.Reservar();
                    valorTotal += assento.PrecoCentavos;
                }

                var reservaId = Guid.NewGuid().ToString("N");
                var expiraEm = agora.AddSeconds(config.TtlReservaSegundos);

                var reserva = new Reserva(
                    reservaId,
                    request.EventoId,
                    request.UsuarioId,
                    assentosUnicos,
                    valorTotal,
                    expiraEm,
                    idempotencyKey);

                await _reservations.AddAsync(reserva, token);
                _seats.UpdateRange(assentos);

                // Publica evento atomicamente via MassTransit Transactional Outbox na mesma transacao local.
                await _publishEndpoint.Publish(new SeatReservedEvent(
                    reserva.ReservaId,
                    reserva.EventoId,
                    reserva.UsuarioId,
                    assentosUnicos,
                    reserva.ValorTotalCentavos,
                    reserva.ExpiraEm,
                    idempotencyKey ?? string.Empty,
                    agora), token);

                await _uow.CommitAsync(token);

                setoresAfetados = assentos.Select(a => a.Setor).ToHashSet(StringComparer.Ordinal);
                return new CreateReservationResult(CreateReservationOutcome.Created, ToResponse(reserva));
            }, ct);

            if (resultado.Response is not null && !string.IsNullOrWhiteSpace(idempotencyKey))
            {
                var idemCacheKey = await _cache.BuildIdempotencyKeyAsync(idempotencyKey, ct);
                await _cache.SetJsonAsync(idemCacheKey, resultado.Response, TimeSpan.FromMinutes(10), ct);
            }

            if (resultado.Outcome == CreateReservationOutcome.Created && setoresAfetados is { Count: > 0 })
                await _cache.InvalidateSectorsAsync(request.EventoId, setoresAfetados, ct);

            return resultado;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } &&
                                           !string.IsNullOrWhiteSpace(idempotencyKey))
        {
            // Fallback definitivo para corrida entre replicas com mesma Idempotency-Key.
            _dbContext.ChangeTracker.Clear();
            var existente = await _reservations.GetByIdempotencyKeyAsync(idempotencyKey, ct);
            if (existente is not null)
            {
                var replay = ToResponse(existente);
                var idemCacheKey = await _cache.BuildIdempotencyKeyAsync(idempotencyKey, ct);
                await _cache.SetJsonAsync(idemCacheKey, replay, TimeSpan.FromMinutes(10), ct);
                return new CreateReservationResult(CreateReservationOutcome.IdempotentReplay, replay);
            }

            throw;
        }
    }

    public async Task<ReservaResponse?> ConsultarReservaAsync(string reservaId, CancellationToken ct)
    {
        var reserva = await _reservations.GetByIdAsync(reservaId, ct);
        if (reserva is null)
            return null;

        if (reserva.EstaExpirada(DateTimeOffset.UtcNow))
        {
            await ExpirarReservaIndividualAsync(reservaId, ct);
            _dbContext.ChangeTracker.Clear();
            reserva = await _reservations.GetByIdAsync(reservaId, ct);
        }

        return reserva is null ? null : ToResponse(reserva);
    }

    public async Task<ReservaInternaResponse?> ObterReservaInternaAsync(string reservaId, CancellationToken ct)
    {
        var reserva = await _reservations.GetByIdAsync(reservaId, ct);
        if (reserva is null)
            return null;

        if (reserva.EstaExpirada(DateTimeOffset.UtcNow))
        {
            await ExpirarReservaIndividualAsync(reservaId, ct);
            _dbContext.ChangeTracker.Clear();
            reserva = await _reservations.GetByIdAsync(reservaId, ct);
        }

        if (reserva is null)
            return null;

        return new ReservaInternaResponse(
            reserva.ReservaId,
            reserva.EventoId,
            reserva.UsuarioId,
            reserva.Status.ToContractString(),
            reserva.ValorTotalCentavos,
            reserva.ExpiraEm,
            reserva.IdempotencyKey,
            reserva.Assentos.Select(a => a.AssentoId).OrderBy(x => x, StringComparer.Ordinal).ToList());
    }

    public async Task<ConfiguracaoResponse> ObterConfigAsync(CancellationToken ct)
    {
        var cfg = await _events.GetConfigAsync(ct);
        return new ConfiguracaoResponse(cfg.TtlReservaSegundos, cfg.AtrasoPagamentoMs);
    }

    /// <summary>
    /// Efetiva atomicamente a reserva e marca assentos como 'vendido' (passo da SAGA),
    /// publicando SeatReservationConfirmedEvent via Transactional Outbox.
    /// Retorna (Found, Confirmed, StatusAtual, ValorTotal).
    /// </summary>
    public async Task<(bool Found, bool Confirmed, string Status, int ValorTotal)> ConfirmarReservaInternaAsync(
        string reservaId,
        CancellationToken ct)
    {
        string? eventoId = null;
        HashSet<string>? setores = null;

        var resultado = await _uow.ExecuteInTransactionAsync(async token =>
        {
            var reserva = await _reservations.GetByIdWithLockAsync(reservaId, token);
            if (reserva is null)
                return (Found: false, Confirmed: false, Status: "not_found", ValorTotal: 0);

            if (reserva.Status == StatusReserva.Confirmada)
                return (Found: true, Confirmed: true, Status: "confirmada", ValorTotal: reserva.ValorTotalCentavos);

            var agora = DateTimeOffset.UtcNow;

            if (reserva.EstaExpirada(agora))
            {
                reserva.Expirar(agora);
                var idsExp = reserva.Assentos.Select(a => a.AssentoId).ToList();
                var assentosExp = await _seats.GetByIdsWithLockAsync(reserva.EventoId, idsExp, token);
                foreach (var a in assentosExp) a.Liberar();
                _seats.UpdateRange(assentosExp);
                await _publishEndpoint.Publish(new SeatReservationExpiredEvent(reserva.ReservaId, reserva.EventoId, idsExp, agora), token);
                await _uow.CommitAsync(token);

                eventoId = reserva.EventoId;
                setores = assentosExp.Select(a => a.Setor).ToHashSet(StringComparer.Ordinal);
                return (Found: true, Confirmed: false, Status: "expirada", ValorTotal: reserva.ValorTotalCentavos);
            }

            if (reserva.Status != StatusReserva.Reservada)
                return (Found: true, Confirmed: false, Status: reserva.Status.ToContractString(), ValorTotal: reserva.ValorTotalCentavos);

            reserva.Confirmar(agora);
            var ids = reserva.Assentos.Select(a => a.AssentoId).ToList();
            var assentos = await _seats.GetByIdsWithLockAsync(reserva.EventoId, ids, token);
            foreach (var a in assentos) a.ConfirmarVenda();
            _seats.UpdateRange(assentos);

            await _publishEndpoint.Publish(new SeatReservationConfirmedEvent(
                reserva.ReservaId,
                reserva.EventoId,
                reserva.UsuarioId,
                ids,
                reserva.ValorTotalCentavos,
                agora), token);

            await _uow.CommitAsync(token);

            eventoId = reserva.EventoId;
            setores = assentos.Select(a => a.Setor).ToHashSet(StringComparer.Ordinal);
            return (Found: true, Confirmed: true, Status: "confirmada", ValorTotal: reserva.ValorTotalCentavos);
        }, ct);

        if (eventoId is not null && setores is { Count: > 0 })
            await _cache.InvalidateSectorsAsync(eventoId, setores, ct);

        return resultado;
    }

    /// <summary>
    /// Executa compensacao SAGA atomicamente: marca reserva como recusada, devolve assentos para 'disponivel'
    /// e publica SeatReleasedEvent via Transactional Outbox.
    /// </summary>
    public async Task<(bool Found, string Status)> LiberarReservaInternaAsync(
        string reservaId,
        string motivo,
        CancellationToken ct)
    {
        string? eventoId = null;
        HashSet<string>? setores = null;

        var resultado = await _uow.ExecuteInTransactionAsync(async token =>
        {
            var reserva = await _reservations.GetByIdWithLockAsync(reservaId, token);
            if (reserva is null)
                return (Found: false, Status: "not_found");

            if (reserva.Status is StatusReserva.Recusada or StatusReserva.Cancelada or StatusReserva.Expirada)
                return (Found: true, Status: reserva.Status.ToContractString());

            if (reserva.Status == StatusReserva.Confirmada)
                return (Found: true, Status: "confirmada");

            var agora = DateTimeOffset.UtcNow;
            reserva.Recusar(agora);

            var ids = reserva.Assentos.Select(a => a.AssentoId).ToList();
            var assentos = await _seats.GetByIdsWithLockAsync(reserva.EventoId, ids, token);
            foreach (var a in assentos) a.Liberar();
            _seats.UpdateRange(assentos);

            await _publishEndpoint.Publish(new SeatReleasedEvent(
                reserva.ReservaId,
                reserva.EventoId,
                ids,
                motivo,
                agora), token);

            await _uow.CommitAsync(token);

            eventoId = reserva.EventoId;
            setores = assentos.Select(a => a.Setor).ToHashSet(StringComparer.Ordinal);
            return (Found: true, Status: "recusada");
        }, ct);

        if (eventoId is not null && setores is { Count: > 0 })
            await _cache.InvalidateSectorsAsync(eventoId, setores, ct);

        return resultado;
    }

    public async Task<VendasTesteResponse> ObterVendasTesteAsync(string eventoId, CancellationToken ct)
    {
        await ExpirarVencidasDoEventoAsync(eventoId, ct);

        var reservas = await _reservations.GetByEventAsync(eventoId, ct);

        var vendas = reservas
            .Where(r => r.Status == StatusReserva.Confirmada)
            .SelectMany(r => r.Assentos.Select(a => new VendaTesteItem(
                r.ReservaId,
                a.AssentoId,
                r.UsuarioId,
                r.IdempotencyKey)))
            .ToList();

        var reservasDto = reservas
            .Select(r => new ReservaTesteItem(
                r.ReservaId,
                r.Status.ToContractString(),
                r.Assentos.Select(a => a.AssentoId).OrderBy(x => x, StringComparer.Ordinal).ToList(),
                r.IdempotencyKey))
            .ToList();

        return new VendasTesteResponse(eventoId, vendas, [], reservasDto);
    }

    public async Task ResetTesteAsync(CancellationToken ct)
    {
        await _bulkLoad.ResetAsync(ct);
        await _cache.BumpEpochAsync(ct);
    }

    public async Task CarregarMassaTesteAsync(CargaPayload payload, CancellationToken ct)
    {
        await _bulkLoad.LoadAsync(payload, ct);
        await _cache.BumpEpochAsync(ct);
    }

    private async Task ExpirarReservasVencidasDosAssentosNaTxAsync(
        string eventoId,
        IReadOnlyList<Assento> assentosTravados,
        DateTimeOffset agora,
        CancellationToken ct)
    {
        var idsReservados = assentosTravados
            .Where(a => a.Status == StatusAssento.Reservado)
            .Select(a => a.AssentoId)
            .ToArray();

        if (idsReservados.Length == 0)
            return;

        var reservasVencidas = await _dbContext.Reservas
            .Include(r => r.Assentos)
            .Where(r => r.EventoId == eventoId &&
                        r.Status == StatusReserva.Reservada &&
                        r.ExpiraEm <= agora &&
                        r.Assentos.Any(ra => idsReservados.Contains(ra.AssentoId)))
            .ToListAsync(ct);

        if (reservasVencidas.Count == 0)
            return;

        var mapa = assentosTravados.ToDictionary(a => a.AssentoId, StringComparer.Ordinal);
        var idsExtras = reservasVencidas
            .SelectMany(r => r.Assentos.Select(a => a.AssentoId))
            .Where(id => !mapa.ContainsKey(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (idsExtras.Count > 0)
        {
            var extras = await _seats.GetByIdsWithLockAsync(eventoId, idsExtras, ct);
            foreach (var extra in extras)
                mapa[extra.AssentoId] = extra;
        }

        foreach (var r in reservasVencidas)
        {
            if (!r.Expirar(agora))
                continue;

            var ids = r.Assentos.Select(a => a.AssentoId).ToList();
            foreach (var id in ids)
            {
                if (mapa.TryGetValue(id, out var assento))
                    assento.Liberar();
            }

            await _publishEndpoint.Publish(new SeatReservationExpiredEvent(r.ReservaId, r.EventoId, ids, agora), ct);
        }

        _seats.UpdateRange(mapa.Values);
    }

    private async Task ExpirarReservaIndividualAsync(string reservaId, CancellationToken ct)
    {
        string? eventoId = null;
        HashSet<string>? setores = null;

        await _uow.ExecuteInTransactionAsync(async token =>
        {
            var reserva = await _reservations.GetByIdWithLockAsync(reservaId, token);
            var agora = DateTimeOffset.UtcNow;
            if (reserva is null || !reserva.EstaExpirada(agora))
                return;

            reserva.Expirar(agora);
            var assentoIds = reserva.Assentos.Select(a => a.AssentoId).ToList();
            var assentos = await _seats.GetByIdsWithLockAsync(reserva.EventoId, assentoIds, token);

            foreach (var assento in assentos)
                assento.Liberar();

            _seats.UpdateRange(assentos);
            await _publishEndpoint.Publish(new SeatReservationExpiredEvent(reserva.ReservaId, reserva.EventoId, assentoIds, agora), token);
            await _uow.CommitAsync(token);

            eventoId = reserva.EventoId;
            setores = assentos.Select(a => a.Setor).ToHashSet(StringComparer.Ordinal);
        }, ct);

        if (eventoId is not null && setores is { Count: > 0 })
            await _cache.InvalidateSectorsAsync(eventoId, setores, ct);
    }

    private async Task ExpirarVencidasDoEventoAsync(string eventoId, CancellationToken ct)
    {
        var agora = DateTimeOffset.UtcNow;
        var temVencidas = await _dbContext.Reservas
            .AsNoTracking()
            .AnyAsync(r => r.EventoId == eventoId && r.Status == StatusReserva.Reservada && r.ExpiraEm <= agora, ct);

        if (!temVencidas)
            return;

        HashSet<string>? setores = null;

        await _uow.ExecuteInTransactionAsync(async token =>
        {
            var vencidas = await _dbContext.Reservas
                .FromSqlRaw(
                    """
                    SELECT reserva_id, evento_id, usuario_id, status, valor_total_centavos,
                           expira_em, idempotency_key, criada_em, atualizada_em
                    FROM reservation_schema.reservas
                    WHERE evento_id = {0} AND status = {1} AND expira_em <= {2}
                    ORDER BY expira_em
                    FOR UPDATE SKIP LOCKED
                    """,
                    eventoId,
                    (int)StatusReserva.Reservada,
                    DateTimeOffset.UtcNow)
                .ToListAsync(token);

            if (vencidas.Count == 0)
                return;

            var ids = vencidas.Select(r => r.ReservaId).ToArray();
            await _dbContext.ReservaAssentos.Where(ra => ids.Contains(ra.ReservaId)).LoadAsync(token);

            var assentoIds = vencidas.SelectMany(r => r.Assentos.Select(a => a.AssentoId)).Distinct(StringComparer.Ordinal).ToList();
            var assentos = await _seats.GetByIdsWithLockAsync(eventoId, assentoIds, token);
            var mapa = assentos.ToDictionary(a => a.AssentoId, StringComparer.Ordinal);
            var now = DateTimeOffset.UtcNow;

            foreach (var r in vencidas)
            {
                if (!r.Expirar(now))
                    continue;

                var rIds = r.Assentos.Select(a => a.AssentoId).ToList();
                foreach (var aid in rIds)
                {
                    if (mapa.TryGetValue(aid, out var assento))
                        assento.Liberar();
                }

                await _publishEndpoint.Publish(new SeatReservationExpiredEvent(r.ReservaId, r.EventoId, rIds, now), token);
            }

            _seats.UpdateRange(assentos);
            await _uow.CommitAsync(token);
            setores = assentos.Select(a => a.Setor).ToHashSet(StringComparer.Ordinal);
        }, ct);

        if (setores is { Count: > 0 })
            await _cache.InvalidateSectorsAsync(eventoId, setores, ct);
    }

    private static ReservaResponse ToResponse(Reserva r) =>
        new(r.ReservaId, r.Status.ToContractString(), r.ValorTotalCentavos, r.ExpiraEm);
}
