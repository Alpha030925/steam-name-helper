using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace SteamNameHelper.Core;

/// <summary>
/// Steam 商店中文名查询：GET store.steampowered.com/api/appdetails?appids={id}&amp;l=schinese，
/// 仅当返回名含 CJK 时接受。429/5xx/网络异常重试共 3 次尝试，退避 retryBaseDelay*(2^n)，
/// 尊重 Retry-After（上限 30 秒）；任一请求收到 429 时全体并发槽进入冷却期，避免继续撞限流。
/// 批量查询有界并发（默认 6 路），逐个回调已完成结果，取消不丢弃已查到的部分。
/// 结论区分 Found / NoChineseName（可负缓存）/ Failed（不可缓存）。
/// 注入的 HttpClient 不 Dispose；自建的随本对象 Dispose。
/// </summary>
public sealed class StoreNameClient : IDisposable
{
    public const int DefaultMaxConcurrency = 6;

    private const int MaxAttempts = 3;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultRetryBaseDelay = TimeSpan.FromSeconds(1);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeSpan _requestDelay;
    private readonly TimeSpan _retryBaseDelay;
    private readonly int _maxConcurrency;

    /// <summary>429 全局冷却截止时间（UTC ticks）；0 表示无冷却。</summary>
    private long _cooldownUntilUtcTicks;
    private bool _disposed;

    /// <param name="requestDelay">每个并发槽两次查询之间的最小间隔；默认 0（靠并发上限与 429 冷却限速）。</param>
    /// <param name="maxConcurrency">批量查询并发上限，默认 6。</param>
    public StoreNameClient(
        HttpClient? http = null,
        TimeSpan? requestDelay = null,
        TimeSpan? retryBaseDelay = null,
        int maxConcurrency = DefaultMaxConcurrency)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
        _requestDelay = requestDelay ?? TimeSpan.Zero;
        _retryBaseDelay = retryBaseDelay ?? DefaultRetryBaseDelay;
        if (_requestDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(requestDelay), "请求间隔不能为负。");
        }

        if (_retryBaseDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryBaseDelay), "重试退避基数不能为负。");
        }

        if (maxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "并发上限至少为 1。");
        }

        _maxConcurrency = maxConcurrency;
    }

    /// <summary>查询单个游戏的商店中文名；无中文名或最终失败返回 null。</summary>
    public async Task<string?> GetChineseNameAsync(uint appId, CancellationToken cancellationToken = default)
    {
        StoreLookupResult result = await LookupChineseNameAsync(appId, cancellationToken).ConfigureAwait(false);
        return result.Status == StoreLookupStatus.Found ? result.ChineseName : null;
    }

    /// <summary>
    /// 先查缓存再决定是否发请求：正缓存命中直接返回；负缓存未过期且未强制刷新时
    /// 直接返回 NoChineseName；其余情况发请求。命中时 FromCache 为 true。
    /// </summary>
    public async Task<StoreLookupResult> LookupChineseNameCachedAsync(
        uint appId,
        IReadOnlyDictionary<uint, StoreCacheEntry> cache,
        DateTimeOffset nowUtc,
        bool forceRefreshNegative = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        if (cache.TryGetValue(appId, out StoreCacheEntry? entry))
        {
            if (!string.IsNullOrWhiteSpace(entry.ChineseName))
            {
                return new StoreLookupResult(appId, StoreLookupStatus.Found, entry.ChineseName, FromCache: true);
            }

            if (!forceRefreshNegative && !StoreCachePolicy.ShouldQuery(entry, nowUtc))
            {
                return new StoreLookupResult(appId, StoreLookupStatus.NoChineseName, null, FromCache: true);
            }
        }

        return await LookupChineseNameAsync(appId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>查询单个游戏并区分结论（Found / NoChineseName / Failed）。取消真正传播。</summary>
    public async Task<StoreLookupResult> LookupChineseNameAsync(
        uint appId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string url = $"https://store.steampowered.com/api/appdetails?appids={appId}&l=schinese";

        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await WaitForCooldownAsync(cancellationToken).ConfigureAwait(false);
            TimeSpan? retryDelay = null;
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(RequestTimeout);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("SteamNameHelper/1.0");
                using HttpResponseMessage response =
                    await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.OK)
                {
                    string body = await response.Content
                        .ReadAsStringAsync(timeoutCts.Token)
                        .ConfigureAwait(false);
                    return ParseLookupResult(body, appId);
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    retryDelay = GetRetryDelay(response, attempt);
                    // 全体并发槽一起冷却，避免其他槽继续撞限流。
                    ExtendCooldown(DateTimeOffset.UtcNow + retryDelay.Value);
                }
                else if ((int)response.StatusCode >= 500)
                {
                    retryDelay = GetRetryDelay(response, attempt);
                }
                else if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    // 商店无此页：确无中文名，可负缓存。
                    return new StoreLookupResult(appId, StoreLookupStatus.NoChineseName, null);
                }
                else
                {
                    // 403 等其余客户端错误可能是风控/临时拦截，不缓存、直接报失败。
                    return new StoreLookupResult(appId, StoreLookupStatus.Failed, null);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                // 网络异常或单请求超时（链接 CTS 触发）：可重试。
                retryDelay = BackoffDelay(attempt);
            }

            if (attempt == MaxAttempts - 1 || retryDelay is null)
            {
                return new StoreLookupResult(appId, StoreLookupStatus.Failed, null);
            }

            if (retryDelay.Value > TimeSpan.Zero)
            {
                await Task.Delay(retryDelay.Value, cancellationToken).ConfigureAwait(false);
            }
        }

        return new StoreLookupResult(appId, StoreLookupStatus.Failed, null);
    }

    /// <summary>
    /// 批量查询：有界并发（maxConcurrency），逐个上报进度并经 onCompleted 交付每个结论
    /// （含 NoChineseName / Failed），调用方可增量落盘；取消时已交付的结果不丢弃，
    /// 方法以 OperationCanceledException 结束。结果字典只含 Found 项；重复 appid 只查一次。
    /// onCompleted 在并发线程上调用且不应抛异常。
    /// </summary>
    public async Task<IReadOnlyDictionary<uint, string>> GetChineseNamesAsync(
        IEnumerable<uint> appIds,
        IProgress<StoreQueryProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Action<StoreLookupResult>? onCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(appIds);
        var distinct = new List<uint>();
        var seen = new HashSet<uint>();
        foreach (uint appId in appIds)
        {
            if (seen.Add(appId))
            {
                distinct.Add(appId);
            }
        }

        var result = new ConcurrentDictionary<uint, string>();
        int completed = 0;
        using var semaphore = new SemaphoreSlim(_maxConcurrency);

        async Task QueryOneAsync(uint appId)
        {
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                StoreLookupResult lookup;
                try
                {
                    lookup = await LookupChineseNameAsync(appId, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    // 单个失败不中断整批（Lookup 正常只返回 Failed，这里兜底未预期异常）。
                    lookup = new StoreLookupResult(appId, StoreLookupStatus.Failed, null);
                }

                if (lookup.Status == StoreLookupStatus.Found && !string.IsNullOrWhiteSpace(lookup.ChineseName))
                {
                    result[appId] = lookup.ChineseName;
                }

                onCompleted?.Invoke(lookup);
                int done = Interlocked.Increment(ref completed);
                progress?.Report(new StoreQueryProgress(done, distinct.Count, appId));

                if (_requestDelay > TimeSpan.Zero)
                {
                    await Task.Delay(_requestDelay, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                semaphore.Release();
            }
        }

        var tasks = new List<Task>(distinct.Count);
        foreach (uint appId in distinct)
        {
            tasks.Add(QueryOneAsync(appId));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return result;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private async Task WaitForCooldownAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            long untilTicks = Volatile.Read(ref _cooldownUntilUtcTicks);
            long remainingTicks = untilTicks - DateTimeOffset.UtcNow.UtcTicks;
            if (remainingTicks <= 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromTicks(remainingTicks), cancellationToken).ConfigureAwait(false);
        }
    }

    private void ExtendCooldown(DateTimeOffset until)
    {
        long candidate = until.UtcTicks;
        long observed;
        while (candidate > (observed = Volatile.Read(ref _cooldownUntilUtcTicks)))
        {
            if (Interlocked.CompareExchange(ref _cooldownUntilUtcTicks, candidate, observed) == observed)
            {
                return;
            }
        }
    }

    private TimeSpan BackoffDelay(int attempt)
    {
        // retryBaseDelay * (2^attempt)，attempt 从 0 起。
        double ticks = _retryBaseDelay.Ticks * Math.Pow(2, attempt);
        return ticks >= TimeSpan.MaxValue.Ticks ? TimeSpan.MaxValue : TimeSpan.FromTicks((long)ticks);
    }

    private TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
        {
            return ClampRetryAfter(delta);
        }

        if (retryAfter?.Date is { } date)
        {
            return ClampRetryAfter(date - DateTimeOffset.UtcNow);
        }

        return BackoffDelay(attempt);
    }

    private static TimeSpan ClampRetryAfter(TimeSpan delay)
    {
        if (delay < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return delay > MaxRetryAfter ? MaxRetryAfter : delay;
    }

    /// <summary>
    /// 解析 {"&lt;id&gt;":{"success":true,"data":{"name":"..."}}}：
    /// success=false 或商店名不含 CJK 为 NoChineseName（可负缓存）；
    /// 结构不符/非法 JSON 为 Failed（不可缓存，避免把异常响应当作无中文名）。
    /// </summary>
    private static StoreLookupResult ParseLookupResult(string body, uint appId)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(appId.ToString(), out JsonElement entry)
                || entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("success", out JsonElement success)
                || success.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return new StoreLookupResult(appId, StoreLookupStatus.Failed, null);
            }

            if (success.ValueKind == JsonValueKind.False)
            {
                return new StoreLookupResult(appId, StoreLookupStatus.NoChineseName, null);
            }

            if (!entry.TryGetProperty("data", out JsonElement data)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("name", out JsonElement nameElement)
                || nameElement.ValueKind != JsonValueKind.String)
            {
                return new StoreLookupResult(appId, StoreLookupStatus.Failed, null);
            }

            string? name = nameElement.GetString()?.Trim();
            return !string.IsNullOrEmpty(name) && NameResolver.ContainsCjk(name)
                ? new StoreLookupResult(appId, StoreLookupStatus.Found, name)
                : new StoreLookupResult(appId, StoreLookupStatus.NoChineseName, null);
        }
        catch (JsonException)
        {
            return new StoreLookupResult(appId, StoreLookupStatus.Failed, null);
        }
    }
}
