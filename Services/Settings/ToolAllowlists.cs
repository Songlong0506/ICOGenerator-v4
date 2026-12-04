using System.Text.Json.Nodes;

namespace ICOGenerator.Services.Settings;

/// <summary>
/// Nguồn DUY NHẤT của vị trí hai allowlist của tool agent trong appsettings:
/// lệnh <c>RunCommand</c> ở <c>Commands:Allowed</c> (cạnh timeout của chính lệnh đó) và đuôi file của tool
/// file ở <c>AgentWorkspace:AllowedFileExtensions</c> (cạnh <c>RootPath</c> — tool file chỉ chạy trong workspace).
/// <para>
/// Trước đây cả hai nằm ở cấp gốc (<c>AllowedCommands</c>, <c>AllowedFileExtensions</c>). Một máy triển khai
/// cũ chưa sửa file vẫn giữ key cũ, nên khi key mới CHƯA có thì đọc key cũ. Không có đường lùi này thì hậu
/// quả không đối xứng: allowlist lệnh rỗng chặn mọi lệnh (agent fail hàng loạt), còn allowlist đuôi file
/// rỗng lại cho qua MỌI đuôi (xem <c>WorkspaceTools.ValidateExtension</c>) — tức âm thầm nới chốt chặn.
/// Lưu lại từ trang Settings sẽ chuyển hẳn sang key mới và xoá key cũ.
/// </para>
/// </summary>
public static class ToolAllowlists
{
    public const string CommandsSection = "Commands";
    public const string CommandsKey = "Allowed";
    public const string FileExtensionsSection = "AgentWorkspace";
    public const string FileExtensionsKey = "AllowedFileExtensions";

    public const string LegacyCommandsKey = "AllowedCommands";
    public const string LegacyFileExtensionsKey = "AllowedFileExtensions";

    public static string[] ReadCommands(IConfiguration configuration) =>
        Read(configuration, $"{CommandsSection}:{CommandsKey}", LegacyCommandsKey);

    public static string[] ReadFileExtensions(IConfiguration configuration) =>
        Read(configuration, $"{FileExtensionsSection}:{FileExtensionsKey}", LegacyFileExtensionsKey);

    /// <summary>True nếu cấu hình vẫn chỉ có key cũ ở cấp gốc cho ít nhất một allowlist (để cảnh báo lúc khởi động).</summary>
    public static bool UsesLegacyKeys(IConfiguration configuration) =>
        (!configuration.GetSection($"{CommandsSection}:{CommandsKey}").Exists()
            && configuration.GetSection(LegacyCommandsKey).Exists())
        || (!configuration.GetSection($"{FileExtensionsSection}:{FileExtensionsKey}").Exists()
            && configuration.GetSection(LegacyFileExtensionsKey).Exists());

    // Bản cho trang Settings, đọc thẳng cây JSON của appsettings.json — cùng luật lùi như IConfiguration.
    public static JsonNode? ReadCommandsNode(JsonObject root) =>
        root[CommandsSection]?[CommandsKey] ?? root[LegacyCommandsKey];

    public static JsonNode? ReadFileExtensionsNode(JsonObject root) =>
        root[FileExtensionsSection]?[FileExtensionsKey] ?? root[LegacyFileExtensionsKey];

    public static void WriteCommands(JsonObject root, JsonArray values) =>
        Write(root, CommandsSection, CommandsKey, LegacyCommandsKey, values);

    public static void WriteFileExtensions(JsonObject root, JsonArray values) =>
        Write(root, FileExtensionsSection, FileExtensionsKey, LegacyFileExtensionsKey, values);

    private static string[] Read(IConfiguration configuration, string key, string legacyKey)
    {
        var section = configuration.GetSection(key);
        if (!section.Exists())
            section = configuration.GetSection(legacyKey);
        return section.Get<string[]>() ?? [];
    }

    // Ghi vào section (giữ "_note" và các key khác của section) rồi xoá key cũ ở gốc, để file chỉ còn MỘT nơi.
    private static void Write(JsonObject root, string section, string key, string legacyKey, JsonArray values)
    {
        if (root[section] is not JsonObject obj)
            root[section] = obj = new JsonObject();
        obj[key] = values;
        root.Remove(legacyKey);
    }
}
