using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SteamNameHelper.Core;

/// <summary>游戏列表导出为 CSV / JSON。</summary>
public static class Exporter
{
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
