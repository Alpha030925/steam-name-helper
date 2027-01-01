using System.Net;
using System.Text;
using Xunit;

namespace SteamNameHelper.Core.Tests;

public class StoreNameClientTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _responses = new();

        public int RequestCount { get; private set; }
        public List<string> UserAgents { get; } = new();
        public List<string> Urls { get; } = new();

        public void Enqueue(HttpStatusCode status, string body = "", string? retryAfter = null)
        {
            _responses.Enqueue((_, _) =>
            {
                var response = new HttpResponseMessage(status)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                if (retryAfter is not null)
                {
                    response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
                }

                return Task.FromResult(response);
            });
        }

        public void EnqueueException(Exception exception)
        {
            _responses.Enqueue((_, _) => Task.FromException<HttpResponseMessage>(exception));
        }

        public void EnqueueDelay(TimeSpan delay)
        {
            _responses.Enqueue(async (_, ct) =>
            {
                await Task.Delay(delay, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? next;
            lock (_responses)
            {
                RequestCount++;
                UserAgents.Add(request.Headers.UserAgent.ToString());
                Urls.Add(request.RequestUri!.ToString());
                next = _responses.Count == 0 ? null : _responses.Dequeue();
            }

            return next is null
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))
                : next(request, cancellationToken);
        }
    }

    /// <summary>同步回调的 IProgress，避免 Progress&lt;T&gt; 异步投递导致断言时序不稳。</summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private static StoreNameClient CreateClient(FakeHandler handler) =>
        new(new HttpClient(handler), requestDelay: TimeSpan.Zero, retryBaseDelay: TimeSpan.Zero);

    private static string SuccessBody(uint appId, string name) =>
        "{\"" + appId + "\":{\"success\":true,\"data\":{\"name\":\"" + name + "\"}}}";

    [Fact]
    public async Task SuccessChineseName()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(730, "反恐精英 2"));
        using StoreNameClient client = CreateClient(handler);

        string? name = await client.GetChineseNameAsync(730);
        Assert.Equal("反恐精英 2", name);
        Assert.Equal(1, handler.RequestCount);
        Assert.Contains("SteamNameHelper/1.0", handler.UserAgents[0]);
        Assert.Contains("appids=730", handler.Urls[0]);
        Assert.Contains("l=schinese", handler.Urls[0]);
    }

    [Fact]
    public async Task SuccessEnglishName_ReturnsNull()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(730, "Counter-Strike 2"));
        using StoreNameClient client = CreateClient(handler);
        Assert.Null(await client.GetChineseNameAsync(730));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task SuccessFalseAndBadJson_ReturnNullWithoutRetry()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.OK, """{"730":{"success":false}}""");
        handler.Enqueue(HttpStatusCode.OK, "不是 JSON");
        using StoreNameClient client = CreateClient(handler);
        Assert.Null(await client.GetChineseNameAsync(730));
        Assert.Null(await client.GetChineseNameAsync(730));
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task ServerErrorThenSuccess_Retries()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.InternalServerError);
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(570, "刀塔 2"));
        using StoreNameClient client = CreateClient(handler);
        Assert.Equal("刀塔 2", await client.GetChineseNameAsync(570));
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task NetworkErrorThenSuccess_Retries()
    {
        var handler = new FakeHandler();
        handler.EnqueueException(new HttpRequestException("连接失败"));
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(570, "刀塔 2"));
        using StoreNameClient client = CreateClient(handler);
        Assert.Equal("刀塔 2", await client.GetChineseNameAsync(570));
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task PersistentServerError_ReturnsNullAfterThreeAttempts()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.ServiceUnavailable);
        handler.Enqueue(HttpStatusCode.ServiceUnavailable);
        handler.Enqueue(HttpStatusCode.ServiceUnavailable);
        using StoreNameClient client = CreateClient(handler);
        Assert.Null(await client.GetChineseNameAsync(730));
        Assert.Equal(3, handler.RequestCount);
    }

    [Fact]
    public async Task NotFound_NoRetry()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.NotFound);
        using StoreNameClient client = CreateClient(handler);
        Assert.Null(await client.GetChineseNameAsync(730));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task RetryAfterZero_OverridesLargeBackoff()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.TooManyRequests, retryAfter: "0");
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(730, "反恐精英 2"));
        // 退避基数设为 30 秒：若不尊重 Retry-After: 0，测试会明显变慢。
        using var client = new StoreNameClient(
            new HttpClient(handler), requestDelay: TimeSpan.Zero, retryBaseDelay: TimeSpan.FromSeconds(30));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("反恐精英 2", await client.GetChineseNameAsync(730));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"耗时 {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        var handler = new FakeHandler();
        handler.EnqueueDelay(TimeSpan.FromSeconds(30));
        using StoreNameClient client = CreateClient(handler);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetChineseNameAsync(730, cts.Token));
    }

    [Fact]
    public async Task CancellationDuringRetryDelayPropagates()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.TooManyRequests, retryAfter: "120");
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(730, "反恐精英 2"));
        using StoreNameClient client = CreateClient(handler);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetChineseNameAsync(730, cts.Token));
    }

    [Fact]
    public async Task BatchProgressAndSingleFailureDoesNotStopBatch()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(730, "反恐精英 2"));
        handler.Enqueue(HttpStatusCode.NotFound); // 570 失败
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(440, "军团要塞 2"));
        using StoreNameClient client = CreateClient(handler);

        var progress = new List<StoreQueryProgress>();
        var syncProgress = new SyncProgress<StoreQueryProgress>(progress.Add);
        IReadOnlyDictionary<uint, string> result = await client.GetChineseNamesAsync(
            new uint[] { 730, 570, 440, 730 }, // 重复 730 只查一次
            syncProgress);

        Assert.Equal(2, result.Count);
        Assert.Equal("反恐精英 2", result[730]);
        Assert.Equal("军团要塞 2", result[440]);
        Assert.Equal(3, handler.RequestCount);
        // 并发完成顺序不保证：只断言进度计数 1..3 与覆盖的 appid 集合。
        Assert.Equal(3, progress.Count);
        Assert.Equal(new[] { 1, 2, 3 }, progress.Select(p => p.Completed).OrderBy(c => c).ToArray());
        Assert.Equal(
            new uint[] { 440, 570, 730 },
            progress.Select(p => p.CurrentAppId).OrderBy(id => id).ToArray());
        Assert.All(progress, p => Assert.Equal(3, p.Total));
    }

    [Fact]
    public async Task LookupDistinguishesNoChineseNameFromFailure()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.OK, """{"730":{"success":false}}"""); // 商店无此页
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(730, "Counter-Strike 2")); // 有页无中文名
        handler.Enqueue(HttpStatusCode.OK, "不是 JSON"); // 解析失败
        handler.Enqueue(HttpStatusCode.NotFound); // 404
        handler.Enqueue(HttpStatusCode.InternalServerError);
        handler.Enqueue(HttpStatusCode.InternalServerError);
        handler.Enqueue(HttpStatusCode.InternalServerError); // 5xx 重试耗尽
        using StoreNameClient client = CreateClient(handler);

        Assert.Equal(StoreLookupStatus.NoChineseName, (await client.LookupChineseNameAsync(730)).Status);
        Assert.Equal(StoreLookupStatus.NoChineseName, (await client.LookupChineseNameAsync(730)).Status);
        Assert.Equal(StoreLookupStatus.Failed, (await client.LookupChineseNameAsync(730)).Status);
        Assert.Equal(StoreLookupStatus.NoChineseName, (await client.LookupChineseNameAsync(730)).Status);
        // 失败不能写负缓存，否则网络抖动会让游戏 30 天查不到译名。
        Assert.Equal(StoreLookupStatus.Failed, (await client.LookupChineseNameAsync(730)).Status);
    }

    [Fact]
    public async Task RetryAfter429WaitsBeforeRetry()
    {
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.TooManyRequests, retryAfter: "1");
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(730, "反恐精英 2"));
        using StoreNameClient client = CreateClient(handler); // 退避基数 0，只剩 Retry-After 生效
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("反恐精英 2", await client.GetChineseNameAsync(730));
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(900), $"耗时 {stopwatch.Elapsed}");
        Assert.Equal(2, handler.RequestCount);
    }

    /// <summary>记录并发峰值并按 appid 决定延迟/结果的 handler。</summary>
    private sealed class TrackingHandler(Func<uint, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        private int _inFlight;
        private int _maxInFlight;
        private int _requestCount;

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);
        public int RequestCount => Volatile.Read(ref _requestCount);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            int current = Interlocked.Increment(ref _inFlight);
            int observed;
            while (current > (observed = Volatile.Read(ref _maxInFlight)))
            {
                Interlocked.CompareExchange(ref _maxInFlight, current, observed);
            }

            try
            {
                string query = request.RequestUri!.Query;
                uint appId = uint.Parse(query.Split('&')[0].Split('=')[1]);
                return await respond(appId, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }

    private static HttpResponseMessage Ok(uint appId) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(SuccessBody(appId, $"游戏{appId}"), Encoding.UTF8, "application/json"),
    };

    [Fact]
    public async Task BatchConcurrencyIsBoundedAndParallel()
    {
        var handler = new TrackingHandler(async (appId, ct) =>
        {
            await Task.Delay(60, ct);
            return Ok(appId);
        });
        using var client = new StoreNameClient(
            new HttpClient(handler),
            requestDelay: TimeSpan.Zero,
            retryBaseDelay: TimeSpan.Zero,
            maxConcurrency: 3);

        uint[] appIds = Enumerable.Range(1, 12).Select(i => (uint)i).ToArray();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        IReadOnlyDictionary<uint, string> result = await client.GetChineseNamesAsync(appIds);
        stopwatch.Stop();

        Assert.Equal(12, result.Count);
        Assert.Equal(12, handler.RequestCount);
        Assert.True(handler.MaxInFlight <= 3, $"并发峰值 {handler.MaxInFlight} 突破上限 3");
        Assert.True(handler.MaxInFlight >= 2, $"并发峰值 {handler.MaxInFlight}，并未并行");
        // 串行需 12*60=720ms；3 路并发约 240ms，留足余量断言明显提速。
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(600), $"耗时 {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task BatchCancellationPreservesCompletedResults()
    {
        // 1、2 立即成功，其余挂起直到取消；取消后已完成结果须经回调交付而非整批丢弃。
        var handler = new TrackingHandler(async (appId, ct) =>
        {
            if (appId > 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }

            return Ok(appId);
        });
        using var client = new StoreNameClient(
            new HttpClient(handler),
            requestDelay: TimeSpan.Zero,
            retryBaseDelay: TimeSpan.Zero,
            maxConcurrency: 6);
        using var cts = new CancellationTokenSource();
        var completed = new List<StoreLookupResult>();
        var gate = new object();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetChineseNamesAsync(
                new uint[] { 1, 2, 3, 4, 5, 6, 7, 8 },
                progress: null,
                cts.Token,
                onCompleted: result =>
                {
                    lock (gate)
                    {
                        completed.Add(result);
                        if (completed.Count == 2)
                        {
                            cts.Cancel();
                        }
                    }
                }));

        Assert.Equal(2, completed.Count);
        Assert.All(completed, r => Assert.Equal(StoreLookupStatus.Found, r.Status));
        Assert.Equal(
            new uint[] { 1, 2 },
            completed.Select(r => r.AppId).OrderBy(id => id).ToArray());
    }

    [Fact]
    public async Task CachedLookupHitsDoNotSendRequest()
    {
        var now = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var cache = new Dictionary<uint, StoreCacheEntry>
        {
            [730] = new("反恐精英 2", now.AddDays(-365)), // 正缓存长期有效
            [570] = new(null, now.AddDays(-1)), // 负缓存未过期
            [440] = new(null, now.AddDays(-31)), // 负缓存已过期
        };
        var handler = new FakeHandler();
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(440, "军团要塞 2"));
        handler.Enqueue(HttpStatusCode.OK, SuccessBody(570, "刀塔 2"));
        using StoreNameClient client = CreateClient(handler);

        StoreLookupResult positive = await client.LookupChineseNameCachedAsync(730, cache, now);
        Assert.Equal(StoreLookupStatus.Found, positive.Status);
        Assert.Equal("反恐精英 2", positive.ChineseName);
        Assert.True(positive.FromCache);

        StoreLookupResult negative = await client.LookupChineseNameCachedAsync(570, cache, now);
        Assert.Equal(StoreLookupStatus.NoChineseName, negative.Status);
        Assert.True(negative.FromCache);
        Assert.Equal(0, handler.RequestCount); // 两次命中均未发请求

        // 负缓存过期后重查。
        StoreLookupResult expired = await client.LookupChineseNameCachedAsync(440, cache, now);
        Assert.Equal("军团要塞 2", expired.ChineseName);
        Assert.False(expired.FromCache);

        // 单查强制刷新可绕过未过期负缓存。
        StoreLookupResult forced = await client.LookupChineseNameCachedAsync(
            570, cache, now, forceRefreshNegative: true);
        Assert.Equal("刀塔 2", forced.ChineseName);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public void StoreCachePolicyShouldQuery()
    {
        var now = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.True(StoreCachePolicy.ShouldQuery(null, now));
        Assert.False(StoreCachePolicy.ShouldQuery(new StoreCacheEntry("反恐精英 2", now.AddYears(-5)), now));
        Assert.False(StoreCachePolicy.ShouldQuery(new StoreCacheEntry(null, now.AddDays(-29)), now));
        Assert.True(StoreCachePolicy.ShouldQuery(new StoreCacheEntry(null, now.AddDays(-30)), now));
        Assert.Equal(TimeSpan.FromDays(30), StoreCachePolicy.NegativeTtl);
    }
}
