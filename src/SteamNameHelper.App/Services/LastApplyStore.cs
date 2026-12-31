using System.IO;
using System.Text.Json;

namespace SteamNameHelper.App.Services;

/// <summary>「上次应用」批次记录（App 层自有 DTO，存于数据目录 last-apply.json）。</summary>
public sealed record LastApplyBatch(DateTimeOffset AppliedAtUtc, List<LastApplyItem> Items);

/// <summary>单条已应用变更：撤销时以 OriginalName 为新名反向写入 TargetFiles。</summary>
public sealed record LastApplyItem(
    uint AppId,
    string OriginalName,
    string AppliedName,
    List<string> TargetFiles,
    string Source);

/// <summary>last-apply.json 的读写。文件损坏时 Load 抛出，由上层记录并按无记录处理。</summary>
public sealed class LastApplyStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public LastApplyStore(string baseDirectory)
    {
        FilePath = Path.Combine(baseDirectory, "last-apply.json");
    }

    public string FilePath { get; }

    public bool Exists => File.Exists(FilePath);

    public LastApplyBatch? Load()
    {
        if (!File.Exists(FilePath))
        {
            return null;
        }

        var json = File.ReadAllText(FilePath);
        return JsonSerializer.Deserialize<LastApplyBatch>(json, JsonOptions);
    }

    public void Save(LastApplyBatch batch)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(batch, JsonOptions));
    }

    public void Delete()
    {
        if (File.Exists(FilePath))
        {
            File.Delete(FilePath);
        }
    }
}
