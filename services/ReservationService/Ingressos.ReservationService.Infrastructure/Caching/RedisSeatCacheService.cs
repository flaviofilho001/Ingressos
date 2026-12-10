using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Ingressos.ReservationService.Infrastructure.Caching;

public interface ISeatCacheService : ISeatCacheInvalidator
{
    Task<string?> GetRawAsync(string key, CancellationToken ct = default);
    Task SetRawAsync(string key, string value, TimeSpan ttl, CancellationToken ct = default);
    Task<T?> GetJsonAsync<T>(string key, CancellationToken ct = default);
    Task SetJsonAsync<T>(string key, T value, TimeSpan ttl, CancellationToken ct = default);
    Task<IAsyncDisposable> AcquireIdempotencyLockAsync(string idempotencyKey, CancellationToken ct = default);
    Task BumpEpochAsync(CancellationToken ct = default);
    Task<string> BuildSectorKeyAsync(string eventoId, string? setor, CancellationToken ct = default);
    Task<string> BuildIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);
}

/// <summary>
/// Cache Redis com epoch O(1) para invalidacao instantanea em reset/carga e lock distribuido
/// para serializar rajadas paralelas com a mesma Idempotency-Key.
/// Degrada com seguranca para semaforo local se o Redis oscilar.
/// </summary>
public sealed class RedisSeatCacheService : ISeatCacheService
{
    private const string EpochRedisKey = "ingressos:res:epoch";

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly IConnectionMultiplexer? _redis;
    private readonly ILogger<RedisSeatCacheService> _logger;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _localLocks = new(StringComparer.Ordinal);
    private long _localEpoch = 1;

    public RedisSeatCacheService(
        ILogger<RedisSeatCacheService> logger,
        IConnectionMultiplexer? redis = null)
    {
        _logger = logger;
        _redis = redis;
    }

    private IDatabase? TryGetDb()
    {
        if (_redis is null || !_redis.IsConnected)
            return null;

        try
        {
            return _redis.GetDatabase();
        }
        catch
        {
            return null;
        }
    }

    private async Task<long> GetEpochAsync()
    {
        var db = TryGetDb();
        if (db is null)
            return Volatile.Read(ref _localEpoch);

        try
        {
            var val = await db.StringGetAsync(EpochRedisKey);
            if (val.HasValue && long.TryParse(val.ToString(), out var parsed))
                return parsed;

            await db.StringSetAsync(EpochRedisKey, 1, when: When.NotExists);
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Falha ao ler epoch do Redis; usando epoch local.");
            return Volatile.Read(ref _localEpoch);
        }
    }

    public async Task BumpEpochAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _localEpoch);
        var db = TryGetDb();
        if (db is null)
            return;

        try
        {
            await db.StringIncrementAsync(EpochRedisKey);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falha ao incrementar epoch do Redis durante reset/carga.");
        }
    }

    public async Task<string> BuildSectorKeyAsync(string eventoId, string? setor, CancellationToken ct = default)
    {
        var epoch = await GetEpochAsync();
        var s = string.IsNullOrWhiteSpace(setor) ? "*" : setor;
        return $"ingressos:e{epoch}:seats:{eventoId}:{s}";
    }

    public async Task<string> BuildIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default)
    {
        var epoch = await GetEpochAsync();
        return $"ingressos:e{epoch}:idem:res:{idempotencyKey}";
    }

    public async Task<string?> GetRawAsync(string key, CancellationToken ct = default)
    {
        var db = TryGetDb();
        if (db is null)
            return null;

        try
        {
            var val = await db.StringGetAsync(key);
            return val.HasValue ? val.ToString() : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task SetRawAsync(string key, string value, TimeSpan ttl, CancellationToken ct = default)
    {
        var db = TryGetDb();
        if (db is null)
            return;

        try
        {
            await db.StringSetAsync(key, value, ttl);
        }
        catch
        {
            // Cache e best-effort; fonte de verdade e o PostgreSQL.
        }
    }

    public async Task<T?> GetJsonAsync<T>(string key, CancellationToken ct = default)
    {
        var raw = await GetRawAsync(key, ct);
        if (raw is null)
            return default;

        try
        {
            return JsonSerializer.Deserialize<T>(raw, JsonOpts);
        }
        catch
        {
            return default;
        }
    }

    public async Task SetJsonAsync<T>(string key, T value, TimeSpan ttl, CancellationToken ct = default)
    {
        var raw = JsonSerializer.Serialize(value, JsonOpts);
        await SetRawAsync(key, raw, ttl, ct);
    }

    public async Task InvalidateSectorsAsync(string eventoId, IEnumerable<string> setores, CancellationToken ct = default)
    {
        var db = TryGetDb();
        if (db is null)
            return;

        try
        {
            var epoch = await GetEpochAsync();
            var keys = setores
                .Distinct(StringComparer.Ordinal)
                .Select(s => (RedisKey)$"ingressos:e{epoch}:seats:{eventoId}:{s}")
                .Append((RedisKey)$"ingressos:e{epoch}:seats:{eventoId}:*")
                .ToArray();

            await db.KeyDeleteAsync(keys);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Falha ao invalidar cache de assentos para evento {EventoId}.", eventoId);
        }
    }

    public async Task<IAsyncDisposable> AcquireIdempotencyLockAsync(string idempotencyKey, CancellationToken ct = default)
    {
        // 1. Semaforo in-process para coalescer rajadas na mesma instancia sem sobrecarregar Redis.
        var semaphore = _localLocks.GetOrAdd(idempotencyKey, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct);

        var db = TryGetDb();
        if (db is null)
            return new LockHandle(semaphore, null, null, null);

        var epoch = await GetEpochAsync();
        var lockKey = $"ingressos:e{epoch}:idem:lock:{idempotencyKey}";
        var token = Guid.NewGuid().ToString("N");
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);

        try
        {
            while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                if (await db.StringSetAsync(lockKey, token, TimeSpan.FromSeconds(10), When.NotExists))
                    return new LockHandle(semaphore, db, lockKey, token);

                await Task.Delay(15, ct);
            }
        }
        catch
        {
            // Se Redis falhar, segue protegido pelo semaforo local + indice unico do PostgreSQL.
        }

        return new LockHandle(semaphore, null, null, null);
    }

    private sealed class LockHandle : IAsyncDisposable
    {
        private readonly SemaphoreSlim _semaphore;
        private readonly IDatabase? _db;
        private readonly string? _lockKey;
        private readonly string? _token;

        public LockHandle(SemaphoreSlim semaphore, IDatabase? db, string? lockKey, string? token)
        {
            _semaphore = semaphore;
            _db = db;
            _lockKey = lockKey;
            _token = token;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_db is not null && _lockKey is not null && _token is not null)
                {
                    const string lua = "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end";
                    await _db.ScriptEvaluateAsync(lua, [(RedisKey)_lockKey], [(RedisValue)_token]);
                }
            }
            catch
            {
                // Ignora erro na liberacao do lock Redis (possui TTL de seguranca).
            }
            finally
            {
                _semaphore.Release();
            }
        }
    }
}
