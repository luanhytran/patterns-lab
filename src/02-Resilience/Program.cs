using System.Diagnostics;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;

// Demo 02: Timeout + Retry + Circuit breaker với Polly.
// Một app chứa cả hai vai để dễ thí nghiệm:
//   /downstream/*   -> "service ngoài" mà ta điều khiển được: ok / flaky / slow / down
//   /client/data    -> gọi service ngoài qua HttpClient có pipeline chịu lỗi
//
// Thứ tự trong pipeline (ngoài vào trong):
//   tổng timeout -> retry -> circuit breaker -> timeout mỗi lần gọi

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5102");

builder.Services.AddSingleton<DownstreamState>();

builder.Services
    .AddHttpClient("downstream", c => c.BaseAddress = new Uri("http://localhost:5102"))
    .AddResilienceHandler("demo", (pipeline, context) =>
    {
        var logger = context.ServiceProvider
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("Resilience");

        // 1. Tổng thời gian tối đa cho cả request (gồm mọi lần retry).
        pipeline.AddTimeout(new HttpTimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(6) });

        // 2. Retry: tối đa 3 lần thử lại, đợi tăng dần kiểu mũ, có jitter để các client không thử lại cùng lúc.
        //    Mặc định xử lý: 5xx, 408, 429, HttpRequestException và timeout.
        pipeline.AddRetry(new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = 3,
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            Delay = TimeSpan.FromMilliseconds(200),
            OnRetry = args =>
            {
                var reason = args.Outcome.Exception?.GetType().Name
                             ?? args.Outcome.Result?.StatusCode.ToString();
                logger.LogWarning("RETRY lần {Attempt} sau {Delay:0}ms (lý do: {Reason})",
                    args.AttemptNumber + 1, args.RetryDelay.TotalMilliseconds, reason);
                return default;
            }
        });

        // 3. Circuit breaker: nếu trong 10s có >= 50% lỗi (tối thiểu 4 lần gọi) thì mở mạch 10s.
        //    Mạch mở = từ chối ngay, không gọi sang service đang hỏng nữa.
        pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
        {
            SamplingDuration = TimeSpan.FromSeconds(10),
            FailureRatio = 0.5,
            MinimumThroughput = 4,
            BreakDuration = TimeSpan.FromSeconds(10),
            OnOpened = args =>
            {
                logger.LogError("CIRCUIT MỞ trong {Seconds}s: từ chối ngay, không gọi service ngoài",
                    args.BreakDuration.TotalSeconds);
                return default;
            },
            OnHalfOpened = _ =>
            {
                logger.LogWarning("CIRCUIT NỬA MỞ: cho thử một request để dò");
                return default;
            },
            OnClosed = _ =>
            {
                logger.LogInformation("CIRCUIT ĐÓNG: service ngoài đã ổn lại");
                return default;
            }
        });

        // 4. Timeout cho từng lần gọi: không chờ một lần gọi chậm quá 1 giây.
        pipeline.AddTimeout(new HttpTimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(1) });
    });

var app = builder.Build();

// ---------- "Service ngoài" điều khiển được ----------

app.MapGet("/downstream/data", async (DownstreamState state) =>
{
    state.Hit();
    switch (state.Mode)
    {
        case "down":
            return Results.StatusCode(503);
        case "flaky":
            if (Random.Shared.NextDouble() < 0.6)
                return Results.StatusCode(503);
            break;
        case "slow":
            await Task.Delay(3000);
            break;
    }
    return Results.Ok(new { message = "xin chào từ service ngoài", atUtc = DateTime.UtcNow });
});

// Đổi chế độ: ok | flaky | slow | down
app.MapPost("/downstream/mode/{mode}", (string mode, DownstreamState state) =>
{
    state.Mode = mode;
    state.ResetCalls();
    return Results.Ok(new { mode });
});

// ---------- Client có pipeline chịu lỗi ----------

app.MapGet("/client/data", async (IHttpClientFactory factory, DownstreamState state) =>
{
    var http = factory.CreateClient("downstream");
    state.ClientRequest();
    var sw = Stopwatch.StartNew();
    try
    {
        var response = await http.GetAsync("/downstream/data");
        var body = await response.Content.ReadAsStringAsync();
        return Results.Json(
            new { status = (int)response.StatusCode, ms = sw.ElapsedMilliseconds, body },
            statusCode: response.IsSuccessStatusCode ? 200 : 502);
    }
    catch (BrokenCircuitException)
    {
        // Thất bại nhanh: mạch đang mở nên không tốn thời gian chờ service hỏng.
        return Results.Json(
            new { error = "circuit đang mở, từ chối ngay", ms = sw.ElapsedMilliseconds },
            statusCode: 503);
    }
    catch (TimeoutRejectedException)
    {
        return Results.Json(
            new { error = "hết thời gian chờ", ms = sw.ElapsedMilliseconds },
            statusCode: 504);
    }
    catch (HttpRequestException ex)
    {
        return Results.Json(
            new { error = ex.Message, ms = sw.ElapsedMilliseconds },
            statusCode: 502);
    }
});

// So sánh: client gọi bao nhiêu lần vs service ngoài thực sự nhận bao nhiêu lần.
app.MapGet("/stats", (DownstreamState state) => new
{
    mode = state.Mode,
    clientRequests = state.ClientRequests,
    downstreamCalls = state.Calls
});

app.Run();

class DownstreamState
{
    int _calls;
    int _clientRequests;

    public string Mode { get; set; } = "ok";
    public int Calls => _calls;
    public int ClientRequests => _clientRequests;

    public void Hit() => Interlocked.Increment(ref _calls);
    public void ClientRequest() => Interlocked.Increment(ref _clientRequests);

    public void ResetCalls()
    {
        Interlocked.Exchange(ref _calls, 0);
        Interlocked.Exchange(ref _clientRequests, 0);
    }
}
