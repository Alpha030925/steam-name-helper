using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SteamNameHelper.Core;

/// <summary>未汉化清单导出格式，由保存对话框所选文件扩展名决定。</summary>
public enum ExportFormat
{
    Csv,
    Json,
}

/// <summary>游戏列表导出为 CSV / JSON。</summary>
public static class Exporter
{
    /// <summary>按文件扩展名判定导出格式：.json 为 JSON，其余（含 .csv 与无扩展名）为 CSV。</summary>
    public static ExportFormat ResolveFormat(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        return Path.GetExtension(fileName).Equals(".json", StringComparison.OrdinalIgnoreCase)
            ? ExportFormat.Json
            : ExportFormat.Csv;
    }

    /// <summary>按格式序列化导出行，内容与 <see cref="ToCsv"/> / <see cref="ToJson"/> 一致。</summary>
    public static string Serialize(IReadOnlyList<ExportRow> rows, ExportFormat format) =>
        format == ExportFormat.Json ? ToJson(rows) : ToCsv(rows);

    /// <summary>
    /// CSV：表头 AppId,CurrentName,ChineseName,Source,Installed；
    /// 字段含逗号/引号/换行时引号包裹并双写引号；行尾 \r\n。
    /// </summary>
    public static string ToCsv(IReadOnlyList<ExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var builder = new StringBuilder();
        builder.Append("AppId,CurrentName,ChineseName,Source,Installed\r\n");
        foreach (ExportRow row in rows)
        {
            builder.Append(row.AppId).Append(',');
            builder.Append(EscapeCsvField(row.CurrentName)).Append(',');
            builder.Append(EscapeCsvField(row.ChineseName ?? string.Empty)).Append(',');
            builder.Append(EscapeCsvField(row.Source)).Append(',');
            builder.Append(row.Installed ? "True" : "False");
            builder.Append("\r\n");
        }

        return builder.ToString();
    }

    /// <summary>JSON：缩进、中文不转义，字段 camelCase。</summary>
    public static string ToJson(IReadOnlyList<ExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        return JsonSerializer.Serialize(rows, options);
    }

    private static string EscapeCsvField(string field)
    {
        if (field.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
        {
            return field;
        }

        return "\"" + field.Replace("\"", "\"\"") + "\"";
    }
}
