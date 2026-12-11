using System.Collections.Concurrent;
using StackExchange.Redis;

namespace Ingressos.PaymentService.Api.Infrastructure;

public sealed class PaymentIdempotencyCoordinator
{
    private readonly IConnectionMultiplexer? _redis;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _localLocks = new(StringComparer.Ordinal);

    public PaymentIdempotencyCoordinator(IConnectionMultiplexer? redis = null) => _redis = redis;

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

        var lockKey = $"ingressos:pay:lock:{key}";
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
        catch
        {
            // Fallback para semaforo local + indices unicos do PostgreSQL.
        }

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
