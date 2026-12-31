using System.Net;
using System.Text.Json;

namespace SteamNameHelper.Core;

/// <summary>
/// Steam 商店中文名查询：GET store.steampowered.com/api/appdetails?appids={id}&amp;l=schinese，
/// 仅当返回名含 CJK 时接受。429/5xx/网络异常重试共 3 次尝试，退避 retryBaseDelay*(2^n)，
/// 尊重 Retry-After（上限 30 秒）；404/解析失败不重试返回 null。取消真正传播。
/// 注入的 HttpClient 不 Dispose；自建的随本对象 Dispose。
/// </summary>
public sealed class StoreNameClient : IDisposable
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultRequestDelay = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan DefaultRetryBaseDelay = TimeSpan.FromSeconds(1);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeSpan _requestDelay;
    private readonly TimeSpan _retryBaseDelay;
    private bool _disposed;

    public StoreNameClient(HttpClient? http = null, TimeSpan? requestDelay = null, TimeSpan? retryBaseDelay = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
        _requestDelay = requestDelay ?? DefaultRequestDelay;
        _retryBaseDelay = retryBaseDelay ?? DefaultRetryBaseDelay;
        if (_requestDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(requestDelay), "请求间隔不能为负。");
        }

        if (_retryBaseDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryBaseDelay), "重试退避基数不能为负。");
        }
    }

    /// <summary>查询单个游戏的商店中文名；无中文名或最终失败返回 null。</summary>
    public async Task<string?> GetChineseNameAsync(uint appId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string url = $"https://store.steampowered.com/api/appdetails?appids={appId}&l=schinese";

        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
                    return ParseChineseName(body, appId);
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests
                    || (int)response.StatusCode >= 500)
                {
                    retryDelay = GetRetryDelay(response, attempt);
                }
                else
                {
                    // 404 等客户端错误不重试。
                    return null;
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
                return null;
            }

            if (retryDelay.Value > TimeSpan.Zero)
            {
                await Task.Delay(retryDelay.Value, cancellationToken).ConfigureAwait(false);
            }
        }

        return null;
    }

    /// <summary>
    /// 批量查询：逐个进行，请求间延迟 requestDelay，逐个上报进度。
    /// 单个失败不中断整批，结果字典只含成功项；重复 appid 只查一次。
    /// </summary>
    public async Task<IReadOnlyDictionary<uint, string>> GetChineseNamesAsync(
        IEnumerable<uint> appIds,
        IProgress<StoreQueryProgress>? progress = null,
        CancellationToken cancellationToken = default)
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

        var result = new Dictionary<uint, string>();
        for (int i = 0; i < distinct.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i > 0 && _requestDelay > TimeSpan.Zero)
            {
                await Task.Delay(_requestDelay, cancellationToken).ConfigureAwait(false);
            }

            uint appId = distinct[i];
            string? name;
            try
            {
                name = await GetChineseNameAsync(appId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // 单个失败不中断整批（GetChineseNameAsync 正常只返回 null，这里兜底未预期异常）。
                name = null;
            }

            if (!string.IsNullOrWhiteSpace(name))
            {
                result[appId] = name;
            }

            progress?.Report(new StoreQueryProgress(i + 1, distinct.Count, appId));
        }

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

    /// <summary>解析 {"&lt;id&gt;":{"success":true,"data":{"name":"..."}}}；不含 CJK 或结构不符返回 null。</summary>
    private static string? ParseChineseName(string body, uint appId)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(appId.ToString(), out JsonElement entry)
                || entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("success", out JsonElement success)
                || success.ValueKind != JsonValueKind.True
                || !entry.TryGetProperty("data", out JsonElement data)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("name", out JsonElement nameElement)
                || nameElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string? name = nameElement.GetString()?.Trim();
            return !string.IsNullOrEmpty(name) && NameResolver.ContainsCjk(name) ? name : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
