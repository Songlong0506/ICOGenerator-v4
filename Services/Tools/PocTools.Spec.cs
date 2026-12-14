using System.ComponentModel;
using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Poc.Spec;

namespace ICOGenerator.Services.Tools;

/// <summary>
/// Các tool của định dạng <c>spec</c>: model viết ĐẶC TẢ MÀN HÌNH (<see cref="PocScreenSpec"/>), code kiểm nó với
/// bản thiết kế (<see cref="PocSpecValidator"/>) rồi dựng vùng nội dung + menu + VIEW AS tất định
/// (<see cref="PocSpecRenderer"/>). Ở định dạng này vùng nội dung KHÔNG được viết tay: các tool HTML từ chối và
/// chỉ sang <c>PatchPocScreens</c>, để mọi màn luôn đi qua cùng một bộ dựng.
/// </summary>
public partial class PocTools
{
    // Bản thiết kế UX của lượt POC (PocBlueprintSource) — null ngoài bước POC hoặc khi chưa thiết kế.
    private PocSpecModel? _blueprint;

    public void SetPocBlueprint(UxBlueprint? blueprint) =>
        _blueprint = blueprint == null ? null : new PocSpecModel(blueprint);

    /// <summary>Có bản thiết kế UX dựng được bản demo (đã nạp bằng <see cref="SetPocBlueprint"/>).</summary>
    public bool CanRenderScreenSpec => _blueprint is { CanRender: true };

    /// <summary>Bản demo đang ở định dạng spec ⇔ có <c>poc-screens.json</c> cạnh nó.</summary>
    public bool IsScreenSpecMode
    {
        get
        {
            EnsureWorkspace();
            return File.Exists(GetSafeFullPath(PocSpecStore.RelativePath));
        }
    }

    public static readonly IReadOnlyList<string> PocSpecBuildToolNames =
    [
        nameof(SetPocScreens), nameof(PatchPocScreens), nameof(GetPocScreens),
        nameof(SetPocScript), nameof(AppendPocScript), nameof(FixPocAndAudit), nameof(AuditPocContent)
    ];

    private const string SpecModeRefusal =
        "This POC is built from its SCREEN SPEC (04_Implementation/poc-screens.json): the content region is generated and cannot be written as HTML. " +
        "Change screens, blocks or sample data with PatchPocScreens (read the current spec with GetPocScreens). Script tools (SetPocScript/AppendPocScript/FixPocAndAudit edits on the script) still work.";

    /// <summary>
    /// Gieo đặc tả mặc định (mọi màn theo pattern, chưa có dữ liệu mẫu) và dựng bản demo khung TRƯỚC khi model
    /// chạy — model mở đầu từ một bản demo đã đủ menu/màn/nút, chỉ còn thêm dữ liệu và tinh chỉnh khối.
    /// Trả <c>false</c> khi không có bản thiết kế dựng được (lượt này lùi về định dạng html).
    /// </summary>
    public async Task<bool> SeedPocScreensAsync(string appName, bool carryOver = false)
    {
        CarriedPocScreens = 0;
        CarriedPocObjects = 0;
        if (_blueprint is not { CanRender: true })
            return false;
        EnsureWorkspace();
        var path = GetSafeFullPath(PocSpecStore.RelativePath);
        var spec = (carryOver ? await CarryOverAsync(path, _blueprint) : null)
                   ?? new PocScreenSpec { AppName = appName.Trim() };
        await PocSpecStore.WriteAsync(path, spec, RunCancellationToken);
        await RenderSpecAsync(spec);
        return true;
    }

    /// <summary>Số màn có khối riêng được giữ lại từ đặc tả trước ở lần gieo gần nhất (0 = gieo khung trống).</summary>
    public int CarriedPocScreens { get; private set; }

    /// <summary>Số đối tượng dữ liệu mẫu được giữ lại từ đặc tả trước ở lần gieo gần nhất.</summary>
    public int CarriedPocObjects { get; private set; }

    // Giữ phần đặc tả cũ còn hợp lệ với bản thiết kế MỚI: từng đối tượng dữ liệu, rồi từng màn (kiểm cùng dữ liệu đã
    // giữ), mỗi phần qua đúng bộ kiểm của SetPocScreens — phần nào lỗi (màn/trường đã bị bỏ, giá trị ra khỏi lựa chọn)
    // thì bỏ riêng phần đó, phần còn lại giữ nguyên kể cả id khối mà ghi chú review đang neo vào.
    private async Task<PocScreenSpec?> CarryOverAsync(string path, PocSpecModel model)
    {
        if (!File.Exists(path))
            return null;
        var previous = await PocSpecStore.ReadAsync(path, RunCancellationToken);
        if (previous == null)
            return null;

        var carried = new PocScreenSpec { AppName = previous.AppName };
        foreach (var (name, records) in previous.Data)
        {
            var probe = new PocScreenSpec { Data = { [name] = records } };
            if (PocSpecValidator.Validate(model, probe).Ok)
                carried.Data[name] = records;
        }
        foreach (var screen in previous.Screens)
        {
            var probe = new PocScreenSpec { Data = carried.Data, Screens = { screen } };
            if (PocSpecValidator.Validate(model, probe).Ok)
                carried.Screens.Add(screen);
        }
        if (carried.Data.Count == 0 && carried.Screens.Count == 0)
            return null;

        CarriedPocScreens = carried.Screens.Count;
        CarriedPocObjects = carried.Data.Count;
        return carried;
    }

    /// <summary>Lượt dựng mới ở định dạng html: bỏ đặc tả cũ, kẻo vòng sau nhận nhầm bản demo là định dạng spec.</summary>
    public void DropPocScreens()
    {
        EnsureWorkspace();
        var path = GetSafeFullPath(PocSpecStore.RelativePath);
        if (File.Exists(path))
            File.Delete(path);
    }

    [Description("Write the WHOLE screen spec of the POC (04_Implementation/poc-screens.json) and rebuild the demo from it. " +
        "The spec is JSON: { \"schemaVersion\": 1, \"appName\": string, \"data\": { \"<Object>\": [ { \"<Field>\": value, … } ] }, \"screens\": [ { \"screen\": \"<Screen name>\", \"subtitle\": string, \"blocks\": [ … ] } ] }. " +
        "Screens, objects and fields must use the EXACT names of the UX design; a screen you leave out (or give no blocks) gets the default blocks of its pattern. " +
        "The code renders the page head, toolbar, table, badges, forms, buttons (label, placement, prominence and 'when' status of every § 6c action), menu and VIEW AS — you choose blocks and data only. " +
        "Errors (unknown screen/object/field, value not in the options, bad number/date) reject the whole call and NOTHING is written; warnings are reported after writing. " +
        "The reply lists the element ids/hooks the logic script can use. Pass audit=true on your last call to run the full audit.")]
    public async Task<string> SetPocScreens(string spec, bool audit = false)
    {
        var parsed = PocSpecStore.Parse(spec, out var error);
        if (parsed == null)
            return error!;
        return await WriteSpecAsync(parsed, audit);
    }

    [Description("Change PART of the screen spec and rebuild the demo: 'screens' = JSON array of screen entries ({ \"screen\", \"subtitle\", \"blocks\" }) that REPLACE the entries of the same screen names (or are added); " +
        "'data' = JSON object { \"<Object>\": [records] } whose objects REPLACE that object's sample records; 'appName' renames the app. Same validation as SetPocScreens — errors write nothing. " +
        "Use this for every content change after the first SetPocScreens, in build, fix and revision rounds alike.")]
    public async Task<string> PatchPocScreens(string? screens = null, string? data = null, string? appName = null, bool audit = false)
    {
        EnsureWorkspace();
        var current = await PocSpecStore.ReadAsync(GetSafeFullPath(PocSpecStore.RelativePath), RunCancellationToken) ?? new PocScreenSpec();

        var screenList = PocSpecStore.ParsePart<List<PocScreen>>(screens, out var screensError);
        if (screensError != null)
            return "'screens': " + screensError;
        var dataMap = PocSpecStore.ParsePart<Dictionary<string, List<Dictionary<string, System.Text.Json.JsonElement>>>>(data, out var dataError);
        if (dataError != null)
            return "'data': " + dataError;
        if (screenList == null && dataMap == null && string.IsNullOrWhiteSpace(appName))
            return "Nothing to change: pass 'screens', 'data' or 'appName'.";

        foreach (var entry in screenList ?? new List<PocScreen>())
        {
            current.Screens.RemoveAll(s => PocSpecModel.SameName(s.Screen, entry.Screen));
            current.Screens.Add(entry);
        }
        foreach (var (name, records) in dataMap ?? new Dictionary<string, List<Dictionary<string, System.Text.Json.JsonElement>>>())
        {
            foreach (var key in current.Data.Keys.Where(k => PocSpecModel.SameName(k, name)).ToList())
                current.Data.Remove(key);
            current.Data[name] = records;
        }
        if (!string.IsNullOrWhiteSpace(appName))
            current.AppName = appName.Trim();

        return await WriteSpecAsync(current, audit);
    }

    [Description("Read the current screen spec of the POC (04_Implementation/poc-screens.json) — the source of every screen of the demo. Call it first in a fix or revision round instead of reading poc-demo.html.")]
    public async Task<string> GetPocScreens()
    {
        EnsureWorkspace();
        var path = GetSafeFullPath(PocSpecStore.RelativePath);
        return File.Exists(path)
            ? await File.ReadAllTextAsync(path, RunCancellationToken)
            : $"No screen spec: {PocSpecStore.RelativePath} does not exist (this POC is written as HTML).";
    }

    private async Task<string> WriteSpecAsync(PocScreenSpec spec, bool audit)
    {
        if (_blueprint is not { CanRender: true })
            return "No UX design with screens is loaded for this run, so the screen spec cannot be rendered. Build the POC with SetPocContent instead.";

        var validation = PocSpecValidator.Validate(_blueprint, spec);
        if (!validation.Ok)
            return validation.ToText();

        EnsureWorkspace();
        await PocSpecStore.WriteAsync(GetSafeFullPath(PocSpecStore.RelativePath), spec, RunCancellationToken);
        var rendering = await RenderSpecAsync(spec);
        if (rendering == null)
            return $"POC content markers not found in {PocTemplate.MockupRelativePath} — the spec was saved but the demo could not be rebuilt.";

        var sb = new StringBuilder();
        sb.AppendLine($"Screen spec saved and the demo rebuilt: {_blueprint.Blueprint.Screens.Count} screen(s), {spec.Data.Sum(d => d.Value.Count)} sample record(s).");
        if (validation.Warnings.Count > 0)
            sb.AppendLine(validation.ToText());
        if (rendering.CustomBlocks.Count > 0)
        {
            sb.AppendLine("Hand-built parts (custom blocks and widgets — run by the browser check, listed for the dev team, reviewed by hand; keep them few):");
            foreach (var custom in rendering.CustomBlocks) sb.AppendLine("- " + custom);
        }
        sb.AppendLine("Hooks for the logic script (ids are stable while the spec keeps the same screens/blocks; every action button carries data-poc-action=\"T-n\"):");
        foreach (var hook in rendering.Hooks) sb.AppendLine("- " + hook);
        var result = sb.ToString().TrimEnd();
        return audit ? result + "\n\n" + await AuditPocContent() : result;
    }

    private async Task<PocSpecRendering?> RenderSpecAsync(PocScreenSpec spec)
    {
        var fullPath = GetSafeFullPath(PocTemplate.MockupRelativePath);
        if (!File.Exists(fullPath) || _blueprint == null)
            return null;
        var rendering = PocSpecRenderer.Render(_blueprint, spec);
        var current = await File.ReadAllTextAsync(fullPath, RunCancellationToken);
        var updated = PocTemplate.ReplaceContent(current, rendering.Content);
        if (updated == null)
            return null;
        if (rendering.AppName.Length > 0)
            updated = PocTemplate.ReplaceAppName(updated, rendering.AppName);
        updated = PocTemplate.ReplaceBreadcrumb(updated, rendering.Breadcrumb);
        updated = PocTemplate.ReplaceNav(updated, rendering.NavItems);
        updated = PocTemplate.ReplaceRoles(updated, rendering.Roles);
        await File.WriteAllTextAsync(fullPath, updated, RunCancellationToken);
        _pocScreensBuilt = 0;
        NarratePocScreens(rendering.Content);
        return rendering;
    }
}
