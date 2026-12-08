using System.Collections.Concurrent;
using System.Text.Json;
using StackExchange.Redis;

// Demo 01: Cache-aside + chống cache stampede.
// Ba endpoint cùng lấy một sản phẩm, khác nhau ở cách dùng cache:
//   /no-cache     -> luôn đọc "DB" (chậm 500ms)
//   /cache-aside  -> đọc cache, miss thì đọc DB rồi ghi cache (dính stampede khi cache trống)
//   /safe         -> cache-aside + khóa theo key + TTL jitter (không bị stampede)

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5101");

builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(builder.Configuration["Redis"] ?? "localhost:6379"));
builder.Services.AddSingleton<FakeDatabase>();
builder.Services.AddSingleton<ProductService>();

var app = builder.Build();

app.MapGet("/product/{id:int}/no-cache", (int id, ProductService s) => s.GetNoCacheAsync(id));
app.MapGet("/product/{id:int}/cache-aside", (int id, ProductService s) => s.GetCacheAsideAsync(id));
app.MapGet("/product/{id:int}/safe", (int id, ProductService s) => s.GetSafeAsync(id));

// Số lần "DB" thật sự bị đọc: con số quan trọng nhất của demo này.
app.MapGet("/stats", (FakeDatabase db) => new { dbHits = db.Hits });

// Xóa cache của product 1..100 và đặt lại bộ đếm, để chạy lại thí nghiệm từ trạng thái "cache trống".
app.MapPost("/reset", async (IConnectionMultiplexer redis, FakeDatabase db) =>
{
    var cache = redis.GetDatabase();
    for (var id = 1; id <= 100; id++)
        await cache.KeyDeleteAsync($"product:{id}");
    db.Reset();
    return Results.Ok(new { reset = true });
});

app.Run();

record Product(int Id, string Name, decimal Price, DateTime LoadedAtUtc);

/// <summary>Giả lập DB chậm: mỗi lần đọc mất 500ms và được đếm lại.</summary>
class FakeDatabase
{
    int _hits;
    public int Hits => _hits;

    public async Task<Product> GetProductAsync(int id)
    {
        Interlocked.Increment(ref _hits);
        await Task.Delay(500);
        return new Product(id, $"Product {id}", 10m * id, DateTime.UtcNow);
    }

    public void Reset() => Interlocked.Exchange(ref _hits, 0);
}

class ProductService(IConnectionMultiplexer redis, FakeDatabase db)
{
    static readonly TimeSpan BaseTtl = TimeSpan.FromSeconds(30);

    readonly IDatabase _cache = redis.GetDatabase();
    // Một khóa cho mỗi cache key (chỉ có tác dụng trong MỘT process, xem README về nhiều instance).
    readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public Task<Product> GetNoCacheAsync(int id) => db.GetProductAsync(id);

    // Cache-aside "ngây thơ": đúng, nhưng khi cache trống mà có N request cùng lúc
    // thì cả N request đều miss và cùng chạy xuống DB.
    public async Task<Product> GetCacheAsideAsync(int id)
    {
        var key = $"product:{id}";

        var cached = await _cache.StringGetAsync(key);
        if (cached.HasValue)
            return Deserialize(cached);

        var product = await db.GetProductAsync(id);
        await _cache.StringSetAsync(key, JsonSerializer.Serialize(product), BaseTtl);
        return product;
    }

    // Cache-aside chống stampede:
    //  1. Chỉ một request được rebuild cache cho mỗi key, các request còn lại chờ.
    //  2. Kiểm tra cache lần nữa sau khi có khóa (double-check), vì người đi trước có thể đã ghi xong.
    //  3. TTL cộng thêm jitter ngẫu nhiên để nhiều key không hết hạn cùng một lúc.
    public async Task<Product> GetSafeAsync(int id)
    {
        var key = $"product:{id}";

        var cached = await _cache.StringGetAsync(key);
        if (cached.HasValue)
            return Deserialize(cached);

        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            cached = await _cache.StringGetAsync(key);
            if (cached.HasValue)
                return Deserialize(cached);

            var product = await db.GetProductAsync(id);
            var ttl = BaseTtl + TimeSpan.FromSeconds(Random.Shared.Next(0, 10));
            await _cache.StringSetAsync(key, JsonSerializer.Serialize(product), ttl);
            return product;
        }
        finally
        {
            gate.Release();
        }
    }

    static Product Deserialize(RedisValue value) =>
        JsonSerializer.Deserialize<Product>((string)value!)!;
}
