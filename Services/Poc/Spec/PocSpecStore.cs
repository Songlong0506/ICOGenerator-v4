using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ICOGenerator.Contracts.Poc;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Đọc/ghi đặc tả màn hình của bản demo — <c>04_Implementation/poc-screens.json</c>, đặt CẠNH
/// <c>poc-demo.html</c>. File này là NGUỒN của vùng nội dung bản demo ở định dạng <c>spec</c>: có file ⇒ bản
/// demo thuộc định dạng spec (vòng chỉnh sửa và chạy tiếp tự nhận ra), sửa nội dung là sửa file này rồi dựng lại.
/// </summary>
public static class PocSpecStore
{
    public const string RelativePath = "04_Implementation/poc-screens.json";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string Serialize(PocScreenSpec spec) => JsonSerializer.Serialize(spec, Json);

    /// <summary>Đọc đặc tả từ chuỗi JSON; lỗi cú pháp ⇒ <c>null</c> kèm câu lỗi để trả lại model.</summary>
    public static PocScreenSpec? Parse(string? json, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "The screen spec is empty.";
            return null;
        }
        try
        {
            var spec = JsonSerializer.Deserialize<PocScreenSpec>(Unwrap(json), Json);
            if (spec == null)
                error = "The screen spec is not a JSON object.";
            return spec;
        }
        catch (JsonException ex)
        {
            error = $"The screen spec is not valid JSON: {ex.Message}";
            return null;
        }
    }

    public static T? ParsePart<T>(string? json, out string? error) where T : class
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(Unwrap(json), Json);
        }
        catch (JsonException ex)
        {
            error = $"Not valid JSON: {ex.Message}";
            return null;
        }
    }

    public static async Task<PocScreenSpec?> ReadAsync(string fullPath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(fullPath))
            return null;
        return Parse(await File.ReadAllTextAsync(fullPath, cancellationToken), out _);
    }

    public static Task WriteAsync(string fullPath, PocScreenSpec spec, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        return File.WriteAllTextAsync(fullPath, Serialize(spec), cancellationToken);
    }

    // Model đôi khi bọc JSON trong ```json … ``` — bóc ra thay vì bắt gửi lại.
    private static string Unwrap(string json)
    {
        var s = json.Trim();
        if (!s.StartsWith("```", StringComparison.Ordinal))
            return s;
        var firstNewline = s.IndexOf('\n');
        var lastFence = s.LastIndexOf("```", StringComparison.Ordinal);
        return firstNewline > 0 && lastFence > firstNewline ? s[(firstNewline + 1)..lastFence].Trim() : s;
    }
}
