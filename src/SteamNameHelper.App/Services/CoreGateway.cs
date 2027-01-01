using SteamNameHelper.Core;

namespace SteamNameHelper.App.Services;

/// <summary>
/// Core 契约中签名表述较简略的调用集中封装于此：
/// JsonStore 的 Load/Save 方法名与 LibraryScanner.Scan 的静态形式按契约推定，
/// 若 Core 实际签名不同，只需修改本文件。
/// </summary>
public sealed class CoreGateway
{
    private readonly JsonStore _store;

    public CoreGateway(string baseDirectory)
    {
        _store = new JsonStore(baseDirectory);
    }

    public string BaseDirectory => _store.BaseDirectory;

    public AppSettings LoadSettings() => _store.LoadSettings();

    public void SaveSettings(AppSettings settings) => _store.SaveSettings(settings);

    public Dictionary<uint, string> LoadCustomNames() => _store.LoadCustomNames();

    public void SaveCustomNames(IReadOnlyDictionary<uint, string> names) => _store.SaveCustomNames(names);

    public Dictionary<uint, StoreCacheEntry> LoadStoreCacheEntries() => _store.LoadStoreCacheEntries();

    public void SaveStoreCacheEntries(IReadOnlyDictionary<uint, StoreCacheEntry> entries) =>
        _store.SaveStoreCacheEntries(entries);

    public Dictionary<uint, AppliedRecord> LoadAppliedState() => _store.LoadAppliedState();

    public void SaveAppliedState(IReadOnlyDictionary<uint, AppliedRecord> state) => _store.SaveAppliedState(state);

    public static ScanResult ScanLibrary(string steamRoot) => new LibraryScanner().Scan(steamRoot);
}
