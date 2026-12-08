using System.Text.Json.Nodes;

namespace ICOGenerator.Services.Settings;

/// <summary>
/// Nguồn DUY NHẤT của vị trí hai allowlist của tool agent trong appsettings:
/// lệnh <c>RunCommand</c> ở <c>Commands:Allowed</c> (cạnh timeout của chính lệnh đó) và đuôi file của tool
/// file ở <c>AgentWorkspace:AllowedFileExtensions</c> (cạnh <c>RootPath</c> — tool file chỉ chạy trong workspace).
/// Lưu ý hậu quả không đối xứng khi thiếu key: allowlist lệnh rỗng chặn mọi lệnh, còn allowlist đuôi file
/// rỗng lại cho qua MỌI đuôi (xem <c>WorkspaceTools.ValidateExtension</c>).
/// </summary>
public static class ToolAllowlists
{
    public const string CommandsSection = "Commands";
    public const string CommandsKey = "Allowed";
    public const string FileExtensionsSection = "AgentWorkspace";
    public const string FileExtensionsKey = "AllowedFileExtensions";

    public static string[] ReadCommands(IConfiguration configuration) =>
        Read(configuration, $"{CommandsSection}:{CommandsKey}");

    public static string[] ReadFileExtensions(IConfiguration configuration) =>
        Read(configuration, $"{FileExtensionsSection}:{FileExtensionsKey}");

    // Bản cho trang Settings, đọc thẳng cây JSON của appsettings.json.
    public static JsonNode? ReadCommandsNode(JsonObject root) => root[CommandsSection]?[CommandsKey];

    public static JsonNode? ReadFileExtensionsNode(JsonObject root) => root[FileExtensionsSection]?[FileExtensionsKey];

    public static void WriteCommands(JsonObject root, JsonArray values) =>
        Write(root, CommandsSection, CommandsKey, values);

    public static void WriteFileExtensions(JsonObject root, JsonArray values) =>
        Write(root, FileExtensionsSection, FileExtensionsKey, values);

    private static string[] Read(IConfiguration configuration, string key) =>
        configuration.GetSection(key).Get<string[]>() ?? [];

    // Ghi vào section, giữ "_note" và các key khác của section.
    private static void Write(JsonObject root, string section, string key, JsonArray values)
    {
        if (root[section] is not JsonObject obj)
            root[section] = obj = new JsonObject();
        obj[key] = values;
    }
}
