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
            RequestCount++;
            UserAgents.Add(request.Headers.UserAgent.ToString());
            Urls.Add(request.RequestUri!.ToString());
            if (_responses.Count == 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            return _responses.Dequeue()(request, cancellationToken);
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
        Assert.Equal(3, progress.Count);
        Assert.Equal(new StoreQueryProgress(1, 3, 730), progress[0]);
        Assert.Equal(new StoreQueryProgress(3, 3, 440), progress[2]);
    }
}
