using System.ComponentModel;
using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Settings;

namespace ICOGenerator.Services.Tools;

public class WorkspaceTools
{
    private readonly IConfiguration _configuration;
    private readonly WorkspacePathResolver _workspacePathResolver;
    private readonly IPocRuntimeChecker _pocRuntimeChecker;
    private readonly PocVisualReviewer _pocVisualReviewer;

    public WorkspaceTools(IConfiguration configuration, WorkspacePathResolver workspacePathResolver, IPocRuntimeChecker pocRuntimeChecker, PocVisualReviewer pocVisualReviewer)
    {
        _configuration = configuration;
        _workspacePathResolver = workspacePathResolver;
        _pocRuntimeChecker = pocRuntimeChecker;
        _pocVisualReviewer = pocVisualReviewer;
    }
    public string CurrentWorkspacePath { get; private set; } = string.Empty;

    // Ambient cancellation for the current agent run, shared with long-running tools (e.g. CommandTools)
    // so a workflow cancel / app shutdown actually stops a spawned process instead of waiting out the timeout.
    public CancellationToken RunCancellationToken { get; private set; } = CancellationToken.None;

    // The AI Design Spec of the current POC run, parsed into the checklist AuditPocContent compares
    // the demo against (missing spec screens, unimplemented business rules). Set by AgentTaskWorker
    // for PocPreview tasks — same scoped-ambient pattern as SetWorkspace; empty elsewhere, which
    // keeps the audit wiring-only exactly as before.
    private PocSpec _pocSpec = PocSpec.Empty;

    // Raw spec + định danh project/run của lượt POC hiện tại — để tầng Visual QA (PocVisualReviewer) gửi
    // spec kèm ảnh và ghi log lời gọi model UI/UX vào đúng project/run. Rỗng ngoài bước POC ⇒ visual QA
    // tự bỏ qua như phần runtime.
    private string? _pocSpecRaw;
    private Guid _pocProjectId;
    private Guid? _pocWorkflowRunId;

    // Text bóc từ Excel/Word người dùng đính kèm — cùng nguồn "dữ liệu mẫu THẬT" đã được nạp vào prompt
    // sinh spec. Ở đây nó đóng vai KIỂM CHỨNG: audit đối chiếu để biết POC có thật sự demo bằng danh mục
    // của đơn vị yêu cầu không, thay vì chỉ hy vọng prompt được nghe lời. null ⇒ tầng đó tự bỏ qua.
    private string? _pocRealSampleData;

    // Kịch bản nghiệm thu của lượt POC hiện tại (xem SetPocUatScenarios). null ⇒ các tầng UAT tự bỏ qua.
    private UatScenarioSet? _pocUat;

    // Progress sink của LƯỢT chạy hiện tại (AgentRunService set như SetRunCancellation) — để các tool POC
    // tường thuật milestone "đã dựng màn hình X" cho người dùng trong lúc chờ, thay vì chỉ feed token câm.
    // Null ngoài một agent run (unit test dựng tay) ⇒ không phát gì.
    private Action<string, string, string?>? _progressSink;
    private int _pocScreensBuilt;

    public void SetWorkspace(string projectKey)
    {
        CurrentWorkspacePath = _workspacePathResolver.GetProjectWorkspacePath(projectKey);
        Directory.CreateDirectory(CurrentWorkspacePath);
    }

    /// <summary>
    /// Đặt gốc workspace bằng đường dẫn TUYỆT ĐỐI thay vì key dự án — cho lượt chạy cần một thư mục riêng
    /// ngoài workspace dự án (biến thể POC thử model, xem <see cref="WorkspacePathResolver.GetPocVariantPath"/>).
    /// Mọi tool vẫn đi qua cùng chốt chặn <see cref="GetSafeFullPath"/>, chỉ là gốc khác.
    /// </summary>
    public void SetWorkspacePath(string fullPath)
    {
        CurrentWorkspacePath = Path.GetFullPath(fullPath);
        Directory.CreateDirectory(CurrentWorkspacePath);
    }

    public void SetRunCancellation(CancellationToken cancellationToken) => RunCancellationToken = cancellationToken;

    // Đăng ký nơi nhận milestone tiến độ cho lượt chạy này (khớp chữ ký onProgress của AgentRunService).
    // Reset bộ đếm màn hình để mỗi POC run đếm lại từ đầu.
    public void SetProgressSink(Action<string, string, string?>? sink)
    {
        _progressSink = sink;
        _pocScreensBuilt = 0;
    }

    // Tường thuật từng màn hình page-view trong đoạn content vừa nạp thành milestone "poc-screen" — UI
    // hiện "Đã dựng màn hình N/M: <tên>" để người dùng thấy POC lớn dần VÀ còn bao xa nữa là xong (M =
    // số màn hình spec yêu cầu; spec không parse được thì đành bỏ mẫu số). Chỉ đếm SECTION page-view
    // (modal/CRUD form không phải màn hình). Không có sink hoặc không có màn hình ⇒ no-op.
    private void NarratePocScreens(string? content)
    {
        if (_progressSink == null)
            return;
        foreach (var label in PocContentScreens.Extract(content))
        {
            _pocScreensBuilt++;
            // POC có thể có màn ngoài spec (vd Login) nên N > M vẫn hợp lệ — khi đó bỏ mẫu số cho đỡ khó hiểu.
            var total = _pocSpec.Screens.Count >= _pocScreensBuilt ? $"/{_pocSpec.Screens.Count}" : "";
            _progressSink.Invoke("poc-screen", $"Đã dựng màn hình {_pocScreensBuilt}{total}: {label}", null);
        }
    }

    public void SetPocSpec(string? aiDesignSpec) => _pocSpec = PocSpec.Parse(aiDesignSpec);

    // Bối cảnh cho tầng Visual QA của AuditPocContent (spec gốc + project/run để log). AgentTaskWorker gọi
    // cho bước PocPreview; ngoài bước đó không set ⇒ visual QA bỏ qua.
    public void SetPocReviewContext(string? aiDesignSpec, Guid projectId, Guid? workflowRunId)
    {
        _pocSpecRaw = aiDesignSpec;
        _pocProjectId = projectId;
        _pocWorkflowRunId = workflowRunId;
    }

    /// <summary>Text bóc từ tài liệu Excel/Word của project cho tầng kiểm dữ liệu mẫu của AuditPocContent.</summary>
    public void SetPocRealSampleData(string? realSampleText) => _pocRealSampleData = realSampleText;

    /// <summary>
    /// Bộ kịch bản nghiệm thu (UAT) của lượt POC này — sinh từ AI Design Spec TRƯỚC khi agent đặt bút, nên
    /// nó là ĐÍCH ĐỘC LẬP chứ không phải assertion agent tự đặt cho mình. AuditPocContent dùng nó hai chỗ:
    /// đối chiếu <c>pocScenarios()</c> có phủ đủ kịch bản không, và lái THẬT từng bước bằng click trong
    /// trình duyệt headless. Không set (ngoài bước POC) ⇒ cả hai tầng tự bỏ qua.
    /// </summary>
    public void SetPocUatScenarios(UatScenarioSet? scenarios) => _pocUat = scenarios;

    [Description("Write a source code or documentation file into the current workspace.")]
    public async Task<string> WriteFile(string relativePath, string content)
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(relativePath);
        ValidateExtension(fullPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(fullPath, content);
        return $"File written: {relativePath}";
    }

    [Description("Write MULTIPLE files into the current workspace in ONE call. " +
        "'files' (required): an array of objects { \"path\": string (relative path), \"content\": string (the full file contents) }. " +
        "STRONGLY PREFER this over many separate WriteFile calls when generating a multi-file project: each agent step is one tool call, so batching 10–20 files per call keeps a large project (dozens/hundreds of files) within the step budget. " +
        "Each file is written independently; a failure on one (e.g. disallowed extension) is reported but does not block the rest. Returns a per-file summary of what was written and what failed.")]
    public async Task<string> WriteFiles(FileWrite[] files)
    {
        EnsureWorkspace();
        if (files == null || files.Length == 0) return "No files provided.";

        var written = new List<string>();
        var errors = new List<string>();
        foreach (var file in files)
        {
            if (file == null || string.IsNullOrWhiteSpace(file.Path))
            {
                errors.Add("(missing path): a file entry has no 'path'.");
                continue;
            }
            try
            {
                var fullPath = GetSafeFullPath(file.Path);
                ValidateExtension(fullPath);
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(fullPath, file.Content ?? string.Empty);
                written.Add(file.Path);
            }
            catch (Exception ex)
            {
                errors.Add($"{file.Path}: {ex.Message}");
            }
        }

        var sb = new System.Text.StringBuilder();
        sb.Append($"Wrote {written.Count} file(s)");
        if (written.Count > 0) sb.Append(": ").Append(string.Join(", ", written));
        sb.Append('.');
        if (errors.Count > 0)
            sb.Append($" Failed {errors.Count}: ").Append(string.Join("; ", errors)).Append('.');
        return sb.ToString();
    }

    private const int MaxFullReadBytes = 200 * 1024;

    [Description("Read a file from the current workspace. Files under 200 KB are returned in full. Only larger files are paginated: pass offset (a line number) to read the next chunk, and the response will end with '[truncated: use offset=N to continue reading]' telling you the exact next line. " +
        "Pass limit (a number of lines) to read ONLY that many lines from offset — e.g. one screen or one function whose line range GetPocOutline gave you (offset = startLine - 1, limit = lineCount). " +
        "A POC file (04_Implementation/poc-demo.html) is always returned with real line numbers and the template's own <style> and shell <script> folded into one line each — they are read-only, so only the menu/topbar, the POC_CONTENT region and the POC_SCRIPT region are shown.")]
    public async Task<string> ReadFile(string relativePath, int offset = 0, int limit = 0)
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(relativePath);
        if (!File.Exists(fullPath)) return $"File not found: {relativePath}";

        var fileSize = new FileInfo(fullPath).Length;
        var text = await File.ReadAllTextAsync(fullPath);
        // Bản POC: gập CSS + script của shell (~165 KB) — xem PocTemplate.ShellLineRanges. Không gập thì một
        // lượt đọc từ đầu phải lội qua ~2.300 dòng CSS mới tới nội dung, và bản demo nhỏ (< 200 KB) bị đổ
        // nguyên cả file (~50k token, phần lớn là shell agent không được sửa) vào context.
        var shell = IsHtml(fullPath) ? PocTemplate.ShellLineRanges(text) : Array.Empty<PocShellBlock>();
        if (shell.Count == 0 && fileSize <= MaxFullReadBytes && limit <= 0)
            return text;

        var lines = SplitLines(text);
        if (offset < 0) offset = 0;
        if (offset >= lines.Count) return $"Offset {offset} exceeds file length ({lines.Count} lines).";

        const int maxChars = 16000;
        var sb = new System.Text.StringBuilder();
        if (shell.Count > 0 && offset == 0)
            sb.Append("[POC file: the template's shell CSS/script are folded (read-only — edit only the menu, POC_CONTENT and POC_SCRIPT); line numbers are the real ones]\n");
        var i = offset;
        // limit > 0: đọc đúng một khoảng dòng (một màn / một hàm theo GetPocOutline) rồi dừng.
        var stopAt = limit > 0 ? Math.Min(lines.Count, offset + limit) : lines.Count;
        while (i < stopAt)
        {
            var block = shell.FirstOrDefault(b => b.Contains(i + 1));
            var line = block is null
                ? $"{i + 1}: {lines[i]}\n"
                : $"{block.StartLine}-{block.EndLine}: [{block.What} — {block.EndLine - block.StartLine + 1} lines folded, read-only]\n";
            if (sb.Length + line.Length > maxChars)
            {
                // Một dòng dài hơn cả trang (file minify) thì vẫn trả phần đầu của nó — không thì offset
                // không bao giờ tiến và model gọi lại mãi cùng một chỗ.
                if (i == offset) { sb.Append($"{i + 1}: {lines[i][..Math.Min(lines[i].Length, maxChars)]}…\n"); i++; }
                break;
            }
            sb.Append(line);
            i = block is null ? i + 1 : block.EndLine;
        }

        // Dừng vì hết `limit` là đúng ý người gọi — không gắn nhãn "truncated" (model sẽ tưởng phải đọc tiếp).
        if (i < lines.Count && (limit <= 0 || i < stopAt))
            sb.Append($"\n...[truncated: use offset={i} to continue reading]");

        return sb.ToString();
    }

    private static bool IsHtml(string path) =>
        path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);

    // Cùng cách tách dòng với File.ReadAllLines (\n, \r\n; không sinh dòng rỗng sau ký tự xuống dòng cuối) để số
    // dòng khớp với PocTemplate.ShellLineRanges, vốn đếm '\n'.
    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
            lines.Add(line);
        return lines;
    }

    [Description("List all files in the current workspace.")]
    public string ListFiles()
    {
        EnsureWorkspace();
        var files = Directory.EnumerateFiles(CurrentWorkspacePath, "*.*", SearchOption.AllDirectories)
            .Where(x => !WorkspaceFileFilter.IsInRegenerableDirectory(CurrentWorkspacePath, x))
            .Select(x => Path.GetRelativePath(CurrentWorkspacePath, x)).Take(500).ToList();
        return files.Count == 0 ? "No files found." : string.Join(Environment.NewLine, files);
    }

    [Description("Search files by keyword in relative path.")]
    public string SearchFiles(string keyword)
    {
        EnsureWorkspace();
        var files = Directory.EnumerateFiles(CurrentWorkspacePath, "*.*", SearchOption.AllDirectories)
            .Where(x => !WorkspaceFileFilter.IsInRegenerableDirectory(CurrentWorkspacePath, x))
            .Select(x => Path.GetRelativePath(CurrentWorkspacePath, x))
            .Where(x => x.Contains(keyword, StringComparison.OrdinalIgnoreCase)).Take(100).ToList();
        return files.Count == 0 ? "No matched files." : string.Join(Environment.NewLine, files);
    }

    // Trần của một lượt tìm kiếm nội dung. Ba con số, ba lý do khác nhau:
    // - kích thước file: một file .min.js hay một dump SQL vài chục MB đọc hết chỉ để tìm một chuỗi là
    //   phí, và nó gần như không bao giờ là chỗ agent cần sửa.
    // - số file quét: chặn thời gian chạy trên workspace đã build (node_modules/bin/obj đã bị lọc,
    //   nhưng một skeleton Angular vẫn còn vài nghìn file nguồn).
    // - số dòng khớp MỖI FILE: một từ khoá phổ biến ("Id") khớp 400 dòng trong một file sẽ đẩy hết các
    //   file còn lại ra khỏi kết quả — mà chính bề RỘNG mới là thứ agent cần để biết nên mở file nào.
    private const long MaxSearchableFileBytes = 1024 * 1024;
    private const int MaxSearchedFiles = 5000;
    private const int MaxMatchesPerFile = 10;
    private const int MaxMatchLineChars = 240;

    [Description("Search the CONTENT of files in the workspace for a keyword (plain substring, case-insensitive) and return matching lines as 'path:line: text'. This is how you LOCATE code before changing it — SearchFiles only matches file paths, so it cannot find where a class, endpoint or setting is actually used. Pass pathFilter to search one sub-tree only (e.g. \"04_Implementation/src/backend\") or ONE file (e.g. \"04_Implementation/poc-demo.html\"), and maxResults to cap how many matching lines come back (default 50, max 200). In a POC file, matches inside the template's read-only shell CSS/script are left out (only their count is reported).")]
    public string SearchInFiles(string keyword, string pathFilter = "", int maxResults = 50)
    {
        EnsureWorkspace();
        if (string.IsNullOrEmpty(keyword))
            return "Keyword is required.";

        string root;
        var singleFile = false;
        if (string.IsNullOrWhiteSpace(pathFilter))
        {
            root = CurrentWorkspacePath;
        }
        else
        {
            // Cùng chốt chặn path-traversal/symlink với mọi tool file; escape thì trả LỖI DẠNG CHUỖI
            // (observation để model đọc rồi gọi lại) chứ không ném ra ngoài vòng lặp agent.
            try { root = GetSafeFullPath(pathFilter.Trim()); }
            catch (InvalidOperationException) { return $"Path is outside the workspace: {pathFilter}"; }
            // pathFilter trỏ vào MỘT file là cách model hỏi tự nhiên nhất ("tìm X trong poc-demo.html") — từ
            // chối nó thì lượt nào cũng mất một lời gọi model để thử lại với thư mục cha.
            singleFile = File.Exists(root);
            if (!singleFile && !Directory.Exists(root)) return $"File or folder not found in the workspace: {pathFilter}";
        }

        maxResults = Math.Clamp(maxResults, 1, 200);
        // Trần mỗi file tồn tại để giữ BỀ RỘNG kết quả qua nhiều file; tìm trong đúng một file thì không có
        // bề rộng nào để giữ.
        var maxMatchesPerFile = singleFile ? maxResults : MaxMatchesPerFile;

        var lines = new List<string>();
        var filesScanned = 0;
        var truncated = false;
        var shellMatches = 0;

        var files = singleFile ? new[] { root } : Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            if (WorkspaceFileFilter.IsInRegenerableDirectory(CurrentWorkspacePath, file)) continue;
            if (++filesScanned > MaxSearchedFiles) { truncated = true; break; }

            long length;
            try { length = new FileInfo(file).Length; }
            catch (IOException) { continue; }
            if (length > MaxSearchableFileBytes || IsBinary(file)) continue;

            var relative = Path.GetRelativePath(CurrentWorkspacePath, file);
            var matchesHere = 0;
            var lineNo = 0;

            try
            {
                // Bản POC: dòng khớp nằm trong CSS/script của shell không trả về — agent không được sửa chúng,
                // và một từ khoá phổ biến ("modal", "pocNavigate") khớp hàng chục dòng shell sẽ đẩy chính dòng
                // của bản demo ra khỏi trần kết quả. Chỉ đếm để báo lại (xem PocTemplate.ShellLineRanges).
                IEnumerable<string> fileLines;
                IReadOnlyList<PocShellBlock> shell = Array.Empty<PocShellBlock>();
                if (IsHtml(file))
                {
                    var text = File.ReadAllText(file);
                    shell = PocTemplate.ShellLineRanges(text);
                    fileLines = SplitLines(text);
                }
                else
                {
                    fileLines = File.ReadLines(file);
                }

                foreach (var line in fileLines)
                {
                    lineNo++;
                    if (line.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (shell.Count > 0 && shell.Any(b => b.Contains(lineNo))) { shellMatches++; continue; }

                    var text = line.Trim();
                    text = TextClip.Ellipsize(text, MaxMatchLineChars);
                    lines.Add($"{relative}:{lineNo}: {text}");

                    if (lines.Count >= maxResults) { truncated = true; break; }
                    if (++matchesHere >= maxMatchesPerFile) { truncated = true; break; }
                }
            }
            catch (IOException) { continue; }

            if (lines.Count >= maxResults) break;
        }

        var shellNote = shellMatches > 0
            ? $"({shellMatches} more match(es) in the POC template's read-only shell CSS/script were left out.)"
            : null;

        if (lines.Count == 0)
            return shellNote is null ? $"No match for '{keyword}'." : $"No match for '{keyword}' outside the POC shell. {shellNote}";

        var result = string.Join(Environment.NewLine, lines);
        if (truncated)
            result += Environment.NewLine + "…[truncated: narrow the keyword or pass pathFilter to see the rest]";
        return shellNote is null ? result : result + Environment.NewLine + shellNote;
    }

    // Heuristic grep chuẩn: một byte NUL trong khối đầu ⇒ file nhị phân, bỏ qua. Rẻ hơn nhiều so với
    // việc nuôi một danh sách đuôi file "được tìm" — danh sách đó luôn thiếu đúng đuôi của dự án kế tiếp.
    private static bool IsBinary(string fullPath)
    {
        try
        {
            using var stream = File.OpenRead(fullPath);
            Span<byte> head = stackalloc byte[8192];
            var read = stream.Read(head);
            return head[..read].IndexOf((byte)0) >= 0;
        }
        catch (IOException)
        {
            return true; // đọc không được thì coi như không tìm được, đừng làm hỏng cả lượt tìm.
        }
    }

    [Description("Replace text in an existing file. 'oldText' must appear EXACTLY ONCE in the file — include enough surrounding lines to make it unique. If it appears more than once the call is REJECTED and nothing is written; only pass replaceAll=true when you really do intend to change every occurrence.")]
    public async Task<string> ReplaceInFile(string relativePath, string oldText, string newText, bool replaceAll = false)
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(relativePath);
        if (!File.Exists(fullPath)) return $"File not found: {relativePath}";
        // Chuỗi rỗng khớp ở MỌI vị trí: string.Replace sẽ chèn newText vào giữa từng ký tự của file.
        if (string.IsNullOrEmpty(oldText)) return "oldText is required.";

        var content = await File.ReadAllTextAsync(fullPath);
        var occurrences = CountOccurrences(content, oldText);
        if (occurrences == 0) return $"Old text not found in file: {relativePath}";

        // Vì sao phải chặn: bản cũ dùng thẳng string.Replace nên MỘT lời gọi nhắm vào một chỗ lại sửa
        // luôn mọi chỗ khác giống hệt — trên code thật (bước BugFix/BuildFix sửa một hàm trong một file
        // vài trăm dòng) đó là hỏng dữ liệu trong im lặng: tool vẫn trả "File updated", build vẫn có thể
        // xanh, và chỗ sai chỉ lộ ra ở một tính năng không ai chạy. Từ chối và NÓI RÕ số chỗ khớp thì
        // model tự thêm ngữ cảnh rồi gọi lại — đúng khuôn ToolArgumentValidator: thà một observation
        // bắt gọi lại còn hơn một lần ghi sai.
        if (occurrences > 1 && !replaceAll)
            return $"Old text appears {occurrences} times in {relativePath} — nothing was written. "
                 + "Add surrounding context to oldText so it matches exactly one place, or pass replaceAll=true to change every occurrence.";

        await File.WriteAllTextAsync(fullPath, content.Replace(oldText, newText));
        return occurrences > 1
            ? $"File updated: {relativePath} ({occurrences} occurrences replaced)."
            : $"File updated: {relativePath}";
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    [Description("Set the POC feature UI AND customise the page shell for the generated demo, in ONE call. " +
        "'content' (required): only the inner HTML for the content region (no <html>/<head>/<body>/sidebar/topbar); it is placed between the POC_CONTENT markers in 04_Implementation/poc-demo.html. " +
        "For WORKING, PERSISTENT CRUD with NO custom <script>, annotate the content with data-crud-* attributes and the shell engine handles add/edit/delete + localStorage automatically: a list <table data-crud-table=\"ENTITY\" data-crud-modal=\"#id\"> whose <thead> has one <th data-field=\"FIELD\"> per column plus a final <th data-actions> (rows you write in <tbody> are seed data); exactly ONE <form data-crud-form=\"ENTITY\"> (inputs use name=\"FIELD\", with a type=submit Save), usually inside a Bootstrap modal; an Add button with data-crud-add=\"ENTITY\"; optional data-crud-title/data-crud-count/data-crud-reset. The form's name=\"…\" must match the table's data-field names. Seed <td> cells may contain rich HTML (images, badges) and are preserved. For a one-click add with no form (e.g. an Add-to-cart/Buy button), put data-crud-add=\"ENTITY\" data-crud-values='{\"field\":\"value\"}' on the button. Wire EVERY data list (data-crud-table + an Add button) and EVERY create/edit form (data-crud-form) this way so the primary actions actually work and persist — don't leave the main buttons as toast-only stubs. " +
        "'appName': the application/product name, shown in the sidebar header and the browser tab — never leave it as the template default \"App Name\". " +
        "'breadcrumb': the top-bar breadcrumb text, e.g. \"Home > Orders\". " +
        "'navItems': the left sidebar menu — a real JSON ARRAY (not a JSON-encoded string) of objects { \"label\": string, \"icon\"?: string, \"children\"?: (string | { \"label\": string, \"icon\"?: string })[] }. 'icon' is an optional Bootstrap Icons name shown before the label (e.g. \"house\", \"cart3\", \"people\", \"bag\", \"gear\"; full list at https://icons.getbootstrap.com — the leading \"bi-\" is optional); set one for every item, and if omitted a neutral default icon is used. 'children' is optional and turns the entry into an expandable group, and \"roles\" (array of role names) limits the entry to those personas. Set these to the real screens, not the template's Overview/Module A/Module B/Settings. " +
        "GROUP THE BULK SCREENS: from THREE screens of the same batch upwards, the catalog screens (names ending in \"Catalog\") go under ONE expandable entry and the report/statistics screens under ONE other — never flat at the top level, or the sidebar buries the real business flow under a run of identical CRUD screens. Label the GROUP in English (\"Catalogs\", \"Reports\") like every other UI label; keep each CHILD label the screen name verbatim so it still matches its section's data-view, and do NOT create a section for the group header. The audit reports a missing grouping as an issue. " +
        "'roles': the ROLES of the spec's Permission Matrix (section 6b; a role named only under Target Users / Actors is fine too), as a JSON ARRAY of strings (e.g. [\"Employee\", \"Manager\", \"HR\"]). Role names ONLY — NEVER a person's name, even when the spec lists demo users: the demo is shown to other people and must not display real employee names, and the audit rejects any entry that is not a spec role. A screen that shows \"my\" data uses a fixed sample record for the current role, without naming anyone in the switcher. They become the VIEW AS switcher pinned at the bottom of the sidebar, so the reviewer changes persona in ONE CLICK — do NOT build a login screen for this (a POC has no backend, so a login form only hides the business behaviour everyone opened the demo to see). The FIRST role is the one the demo opens with. Restrict a menu entry to some of them with \"roles\" on that navItems entry, and a screen with data-roles=\"Manager,HR\" on its <section class=\"page-view\">; anything untagged is visible to every role. Employee is the BASE role (everyone — Manager, HOD, HR — is also an Employee): an entry or screen tagged with Employee is open to every role, so never list other roles next to it. Omit 'roles' only when the spec has a single actor. " +
        "The rest of the shell (style/script, topbar, popups) is kept untouched. Use this instead of ReplaceInFile for the POC.")]
    public async Task<string> SetPocContent(string content, string? appName = null, string? breadcrumb = null, JsonElement? navItems = null, JsonElement? roles = null)
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(PocTemplate.MockupRelativePath);
        if (!File.Exists(fullPath)) return $"File not found: {PocTemplate.MockupRelativePath}";

        var current = await File.ReadAllTextAsync(fullPath);
        var updated = PocTemplate.ReplaceContent(current, content ?? string.Empty);
        if (updated == null)
            return $"POC content markers not found in file: {PocTemplate.MockupRelativePath}";

        // Customise the shell bits outside the content markers (App Name, title, breadcrumb, menu). Each step no-ops on empty/malformed input, so a slip in one never blocks the others or the content — worst case the shell stays as the template, never a failure. The MENU outcome is reported back explicitly: a dropped navItems used to return plain success, so the agent believed the sidebar was rebuilt while the demo kept the template tabs (sections present, no tab to open them) — and nothing downstream could repair it.
        if (!string.IsNullOrWhiteSpace(appName))
            updated = PocTemplate.ReplaceAppName(updated, appName);
        if (!string.IsNullOrWhiteSpace(breadcrumb))
            updated = PocTemplate.ReplaceBreadcrumb(updated, breadcrumb);
        string navNote;
        if (navItems is { } navJson)
        {
            var items = PocNavItem.ParseList(navJson);
            if (items.Count == 0)
            {
                navNote = " WARNING: 'navItems' could not be read as a menu — the sidebar was NOT updated and still shows the template items, which will not match your screens. Send navItems as a JSON ARRAY of { \"label\", \"icon\", \"children\" } objects (NOT a JSON-encoded string). Re-issue SetPocContent NOW with the same content plus valid navItems, BEFORE any AppendPocContent.";
            }
            else
            {
                var withNav = PocTemplate.ReplaceNav(updated, items);
                navNote = ReferenceEquals(withNav, updated)
                    ? " WARNING: the sidebar <nav> anchor was not found in the file, so the menu could not be rebuilt and was left unchanged."
                    : $" Sidebar menu rebuilt with {items.Count} top-level item(s).";
                updated = withNav;
            }
        }
        else
        {
            navNote = " WARNING: no 'navItems' was given — the sidebar menu was left as-is. If you have not set the menu yet it still shows the template items (Overview/Records/…), which will not match your screens; re-issue SetPocContent NOW with the same content plus navItems, BEFORE any AppendPocContent.";
        }

        // Khối VIEW AS (cuối sidebar) là chỗ đổi vai của bản demo — thay cho màn đăng nhập giả. Không
        // gửi 'roles' KHÔNG phải lỗi (spec một vai thì shell tự ẩn khối), nên chỉ báo lại khi gửi mà đọc
        // không ra: im lặng bỏ qua sẽ để agent tin là đã có bộ chuyển vai trong khi sidebar trống trơn.
        var roleNote = string.Empty;
        if (roles is { } rolesJson)
        {
            var parsed = PocRole.ParseList(rolesJson);
            if (parsed.Count == 0)
            {
                roleNote = " WARNING: 'roles' could not be read — the VIEW AS switcher was NOT built. Send it as a JSON ARRAY of role names, e.g. [\"Employee\", \"Manager\"].";
            }
            else
            {
                var withRoles = PocTemplate.ReplaceRoles(updated, parsed);
                roleNote = ReferenceEquals(withRoles, updated)
                    ? " WARNING: the VIEW AS anchor was not found in the file, so the role switcher could not be built."
                    : $" VIEW AS switcher built with {parsed.Count} role(s): {string.Join(", ", parsed)} (first one is the default).";
                updated = withRoles;
            }
        }

        await File.WriteAllTextAsync(fullPath, updated);
        // SetPocContent GHI ĐÈ cả vùng nội dung ⇒ đây là màn hình ĐẦU TIÊN: đếm lại từ 0.
        _pocScreensBuilt = 0;
        NarratePocScreens(content);
        return $"POC content updated: {PocTemplate.MockupRelativePath}." + navNote + roleNote;
    }

    [Description("Append MORE feature HTML to the END of the POC content region in 04_Implementation/poc-demo.html, after what's already there. " +
        "Use this to build a large POC across a FEW calls so no single call has to carry the whole page — one call with the entire page is what gets cut off at the token limit (finish_reason=length). " +
        "Flow: call SetPocContent ONCE first (it sets appName/breadcrumb/navItems and writes the FIRST batch of screens, replacing the region), then call AppendPocContent with the REMAINING screens in BATCHES of 2–3 `<section class=\"page-view\" data-view=\"…\">` screens per call (or all the modals) — NOT one call per section: every extra call is another agent step that resends the whole history. Keep each call under ~12k tokens (~40 KB): the gateway drops a response that takes more than ~5 minutes to generate. Do NOT call SetPocContent again — it would overwrite everything appended so far. " +
        "'content' (required): the inner HTML to append — same rules as SetPocContent's content (no <html>/<head>/<body>/sidebar/topbar; wrap each screen in its own page-view section; place modals after the sections). " +
        "When every screen and modal has been appended, return your final result — do not re-read the file.")]
    public async Task<string> AppendPocContent(string content)
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(PocTemplate.MockupRelativePath);
        if (!File.Exists(fullPath)) return $"File not found: {PocTemplate.MockupRelativePath}";
        if (string.IsNullOrWhiteSpace(content)) return "No content to append.";

        var current = await File.ReadAllTextAsync(fullPath);
        var updated = PocTemplate.AppendContent(current, content);
        if (updated == null)
            return $"POC content markers not found in file: {PocTemplate.MockupRelativePath}";

        await File.WriteAllTextAsync(fullPath, updated);
        NarratePocScreens(content);
        return $"POC content appended: {PocTemplate.MockupRelativePath}";
    }

    [Description("Set the POC page-logic JavaScript of 04_Implementation/poc-demo.html (REPLACES the dedicated POC_SCRIPT region; the shell script, Bootstrap and the data-crud-* engine stay untouched and keep working). " +
        "Call it ONCE, AFTER all SetPocContent/AppendPocContent calls, to make the AI Design Spec's business rules actually behave in the demo: compute derived values (totals, weighted averages, ratings) from the seed data instead of hard-coding numbers, drive status/sign state transitions (lock/unlock controls, swap badges, revoke signatures on edit), and re-render whatever depends on the current persona. Roles themselves are the SHELL's job — the VIEW AS switcher built from SetPocContent's 'roles' hides the menu items a role cannot open; do NOT write a login screen or your own menu filtering. Read the persona with window.pocRole() and re-render on window.pocOnRoleChange(role) (or the 'poc:rolechange' event). " +
        "'script' (required): PURE JavaScript only — no <script> tag, no external libraries/CDN, no frameworks; plain DOM APIs. It runs AFTER the shell script, so window.pocToast(msg) shows the standard toast and window.pocNavigate(label) opens a screen exactly like a sidebar click (falling back to a direct view switch for screens not in the menu, e.g. Login). " +
        "The shell delegates sidebar clicks, so menu items this script renders at runtime (role simulation) navigate on their own: NEVER bind your own click handler on a .nav-item, and never call pocNavigate() from inside such a handler — use pocNavigate(label) only to navigate programmatically. " +
        "Declare functions globally so onclick=\"…\" attributes in the content can call them, and put data-no-toast on buttons this script fully handles so the shell's generic click-toast doesn't double up. " +
        "If the logic is too long for one call, send the core here and add the rest with AppendPocScript (split at whole-function boundaries). " +
        "'audit': pass true on the LAST script call (content already complete) to run AuditPocContent right after writing and get its report in this same reply — saves a whole agent step.")]
    public async Task<string> SetPocScript(string script, bool audit = false)
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(PocTemplate.MockupRelativePath);
        if (!File.Exists(fullPath)) return $"File not found: {PocTemplate.MockupRelativePath}";
        if (string.IsNullOrWhiteSpace(script)) return "No script provided.";

        var current = await File.ReadAllTextAsync(fullPath);
        var updated = PocTemplate.ReplaceScript(current, script);
        if (updated == null)
            return $"POC script region not found: {PocTemplate.MockupRelativePath}";

        await File.WriteAllTextAsync(fullPath, updated);
        return await WithOptionalAuditAsync($"POC script updated: {PocTemplate.MockupRelativePath}", audit);
    }

    [Description("Append MORE JavaScript to the END of the POC_SCRIPT region of 04_Implementation/poc-demo.html, after what SetPocScript wrote, so long page logic can be delivered across several small calls instead of one big call that gets cut off at the token limit (finish_reason=length). " +
        "Same rules as SetPocScript's 'script': pure JavaScript only — no <script> tag, no external libraries. Chunks share one script element and run in order, so split at whole-function boundaries (never mid-function or mid-string). " +
        "'audit': pass true on the LAST script chunk to run AuditPocContent right after writing and get its report in this same reply.")]
    public async Task<string> AppendPocScript(string script, bool audit = false)
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(PocTemplate.MockupRelativePath);
        if (!File.Exists(fullPath)) return $"File not found: {PocTemplate.MockupRelativePath}";
        if (string.IsNullOrWhiteSpace(script)) return "No script provided.";

        var current = await File.ReadAllTextAsync(fullPath);
        var updated = PocTemplate.AppendScript(current, script);
        if (updated == null)
            return $"POC script region not found: {PocTemplate.MockupRelativePath}";

        await File.WriteAllTextAsync(fullPath, updated);
        return await WithOptionalAuditAsync($"POC script appended: {PocTemplate.MockupRelativePath}", audit);
    }

    // Ghi xong rồi tự kiểm NGAY trong cùng lời gọi tool: ở agent loop mỗi lượt model là một lần gửi lại toàn
    // bộ lịch sử (~100k+ token ở cuối lượt dựng POC), nên một lượt chỉ để nói "giờ audit đi" là lượt đắt nhất
    // mà không viết thêm chữ nào.
    private async Task<string> WithOptionalAuditAsync(string writeResult, bool audit) =>
        audit ? writeResult + "\n\n" + await AuditPocContent() : writeResult;

    /// <summary>
    /// Bộ tool DUY NHẤT của lượt agent dựng POC MỚI (không phải vòng "Yêu cầu chỉnh sửa"). Ca thật với
    /// <c>claude-sonnet-5-5</c>: còn đủ tool của Developer thì 5/13 lượt đi săn một lỗi cú pháp JS — tìm
    /// <c>";;"</c> bằng SearchInFiles, ReadFile cả poc-demo.html (prompt +53k token cho mọi lượt sau), tự viết
    /// <c>chk.js</c> rồi chạy <c>node</c>. Model tự viết toàn bộ nội dung nên không cần đọc lại; vị trí lỗi JS
    /// đã có trong báo cáo audit (<see cref="PocScriptErrorLocator"/>); sửa là <c>FixPocAndAudit</c>. Vòng chỉnh
    /// sửa thì giữ đủ tool: model chưa thấy bản demo đang có nên phải đọc được nó.
    /// </summary>
    /// <summary>
    /// Bản đồ của bản demo theo số dòng thật (màn hình, modal, hàm/dữ liệu của script) — xem
    /// <see cref="PocOutline"/>. Dành cho vòng SỬA: model không nhớ bản demo, có bản đồ thì đọc đúng khoảng dòng
    /// của màn cần sửa thay vì lật cả file từng trang (mỗi trang nằm lại trong context của mọi lượt sau).
    /// </summary>
    [Description("Get a compact MAP of the POC (04_Implementation/poc-demo.html) with REAL line numbers: every screen (page-view section), every modal, and every top-level function/data declaration of the POC_SCRIPT region. " +
        "Call this FIRST in a revision/fix round, then read only the blocks you need with ReadFile(relativePath, offset = startLine - 1, limit = lineCount) — do NOT page through the whole file.")]
    public async Task<string> GetPocOutline()
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(PocTemplate.MockupRelativePath);
        if (!File.Exists(fullPath)) return $"File not found: {PocTemplate.MockupRelativePath}";
        return PocOutline.Build(await File.ReadAllTextAsync(fullPath), PocTemplate.MockupRelativePath);
    }

    public static readonly IReadOnlyList<string> PocBuildToolNames =
    [
        nameof(SetPocContent), nameof(AppendPocContent), nameof(SetPocScript), nameof(AppendPocScript),
        nameof(FixPocAndAudit), nameof(AuditPocContent)
    ];

    [Description("Fix the POC in ONE call and re-audit it in the same reply: apply MANY find/replace edits to 04_Implementation/poc-demo.html, optionally append missing sections/modals and extra JavaScript, then AuditPocContent runs automatically and its full report is returned. " +
        "Use this for EVERY repair round after an audit instead of a chain of ReplaceInFile/AppendPocContent/AuditPocContent calls — put ALL the fixes for the reported ISSUES into this single call. " +
        "'edits': array of { \"find\": string, \"replace\": string }. Each 'find' is searched in the POC content region and the POC script region (NOT the shell) and must match EXACTLY ONE place — include enough surrounding text; an edit that matches zero or several places is skipped and reported, the others still apply. " +
        "'appendContent': optional HTML appended to the end of the content region (missing page-view sections, modals) — same rules as AppendPocContent. " +
        "'appendScript': optional JavaScript appended to the end of the script region (missing functions, pocSelfTest/pocScenarios entries as whole functions) — same rules as AppendPocScript. " +
        "To rewrite the WHOLE logic use SetPocScript with audit=true instead. If nothing could be applied, the audit is skipped and the failures are returned so you can correct them.")]
    public async Task<string> FixPocAndAudit(PocEdit[]? edits = null, string? appendContent = null, string? appendScript = null)
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(PocTemplate.MockupRelativePath);
        if (!File.Exists(fullPath)) return $"File not found: {PocTemplate.MockupRelativePath}";

        var current = await File.ReadAllTextAsync(fullPath);
        var updated = current;
        var applied = new List<string>();
        var failures = new List<string>();

        var textEdits = (edits ?? [])
            .Where(e => e != null && !string.IsNullOrEmpty(e.Find))
            .Select(e => new PocTextEdit(e.Find, e.Replace ?? string.Empty))
            .ToList();
        if (textEdits.Count > 0)
        {
            var content = PocTemplate.GetContentBody(updated);
            var script = PocTemplate.GetScriptBody(updated);
            var (regions, editFailures) = PocTextEdits.Apply([content, script], textEdits);
            failures.AddRange(editFailures);
            if (regions[0] != content)
                updated = PocTemplate.ReplaceContent(updated, regions[0].Trim()) ?? updated;
            if (regions[1] != script)
                updated = PocTemplate.ReplaceScript(updated, regions[1]) ?? updated;
            var ok = textEdits.Count - editFailures.Count;
            if (ok > 0)
                applied.Add($"{ok}/{textEdits.Count} edit(s) applied");
        }

        if (!string.IsNullOrWhiteSpace(appendContent))
        {
            var next = PocTemplate.AppendContent(updated, appendContent);
            if (next == null)
            {
                failures.Add("appendContent: POC content markers not found.");
            }
            else
            {
                updated = next;
                applied.Add("content appended");
                NarratePocScreens(appendContent);
            }
        }

        if (!string.IsNullOrWhiteSpace(appendScript))
        {
            var next = PocTemplate.AppendScript(updated, appendScript);
            if (next == null)
            {
                failures.Add("appendScript: POC script region not found.");
            }
            else
            {
                updated = next;
                applied.Add("script appended");
            }
        }

        var sb = new System.Text.StringBuilder();
        if (applied.Count == 0)
        {
            sb.AppendLine("Nothing was applied — the audit was NOT re-run (the file is unchanged).");
            foreach (var failure in failures)
                sb.AppendLine("- " + failure);
            if (failures.Count == 0)
                sb.AppendLine("- No edits/appendContent/appendScript were provided.");
            return sb.ToString().TrimEnd();
        }

        await File.WriteAllTextAsync(fullPath, updated);
        sb.AppendLine($"POC updated: {string.Join(", ", applied)}.");
        if (failures.Count > 0)
        {
            sb.AppendLine("NOT applied (fix these in the next call):");
            foreach (var failure in failures)
                sb.AppendLine("- " + failure);
        }

        sb.AppendLine();
        sb.Append(await AuditPocContent());
        return sb.ToString();
    }

    [Description("Audit the generated POC (04_Implementation/poc-demo.html) and report concrete defects to fix before finishing. It checks the wiring — sidebar menu items without a matching page-view section (clicking them would change nothing), sections unreachable from the menu, duplicate element ids or reuse of the shell's reserved ids, modal triggers pointing at missing ids, data-crud tables without a matching form or with mismatched field names, an empty POC logic script — AND coverage against the AI Design Spec of this run: every screen of '§ Screens To Generate' missing from the demo is an ISSUE, and the spec's business rules are echoed as a checklist you must verify actually behaves. It also checks the SAMPLE DATA and the UI LANGUAGE: when the user attached spreadsheets/Word documents, the demo must seed its lists with the real names and catalogue values from those files (none of them on screen is an ISSUE), placeholder names ('Nguyễn Văn A', 'Product B', 'Lorem ipsum', example.com addresses) are reported, and a Vietnamese spec whose demo shows no Vietnamese text at all is an ISSUE. It also opens the POC in a headless browser (RUNTIME) to collect JS errors, run window.pocSelfTest() (per-rule assertions) and window.pocScenarios() (end-to-end multi-screen business journeys), and — when a UI/UX vision agent is configured — has that agent review a screenshot of every screen for visual defects (blank screens, broken layout, wrong language) reported as VISUAL ISSUES/WARNINGS to fix the same way. " +
        "Prefer NOT calling it on its own: pass audit=true to the last SetPocScript/AppendPocScript call, and fix reported ISSUES with FixPocAndAudit (all fixes in one call, re-audits automatically) — each standalone call costs an extra agent step. Up to 3 audit rounds before returning your final result. It reads the file for you — do NOT re-read poc-demo.html with ReadFile.")]
    public async Task<string> AuditPocContent() => (await RunPocAuditAsync()).Report;

    /// <summary>
    /// Vòng tự kiểm CHỐT do code gọi chứ không phải agent — cùng một lượt audit với tool
    /// <see cref="AuditPocContent"/> (và cũng ghi <c>poc-verification.json</c>), nhưng trả bản chụp kết quả có
    /// cấu trúc thay vì báo cáo chữ cho model. Người gọi là cổng kịch bản nghiệm thu ở worker
    /// (<see cref="Workflows.PocUatGate"/>): nó cần biết CHÍNH XÁC kịch bản nào còn gãy, và không được đọc lại
    /// file JSON vì lần ghi file là fail-open — ghi hỏng thì file còn là kết quả của vòng TRƯỚC.
    /// <c>null</c> khi chưa có bản demo. Không có <c>[Description]</c> ⇒ không phải tool của agent.
    /// </summary>
    public async Task<PocVerificationSummary?> AuditPocForGateAsync() => (await RunPocAuditAsync()).Summary;

    private async Task<(string Report, PocVerificationSummary? Summary)> RunPocAuditAsync()
    {
        EnsureWorkspace();
        var fullPath = GetSafeFullPath(PocTemplate.MockupRelativePath);
        if (!File.Exists(fullPath)) return ($"File not found: {PocTemplate.MockupRelativePath}", null);

        var current = await File.ReadAllTextAsync(fullPath);
        var audit = PocAudit.RunDetailed(current, _pocSpec, new PocSampleDataContext(_pocRealSampleData));
        var report = audit.Report;

        // Chỉ chụp ảnh khi tầng Visual QA thực sự chạy được (có agent UI/UX vision) — không thì khỏi chụp phí.
        var wantVisual = await _pocVisualReviewer.IsConfiguredAsync(RunCancellationToken);

        // Tầng RUNTIME nối sau audit tĩnh: mở POC trong Chromium headless, đi qua từng màn hình, gom lỗi
        // JS và chạy window.pocSelfTest() — lớp lỗi mà scan chuỗi không thấy (một TypeError làm chết cả
        // trang nhưng markup vẫn "đúng"). Fail-open: môi trường không có browser thì ghi chú SKIPPED và
        // giữ nguyên phần tĩnh.
        var runtime = await _pocRuntimeChecker.CheckAsync(fullPath, wantVisual, _pocUat?.Scenarios, RunCancellationToken);
        var sb = new System.Text.StringBuilder(report);
        sb.AppendLine();
        if (!runtime.Ran)
        {
            sb.Append($"RUNTIME CHECK: SKIPPED — {runtime.SkipReason}");
        }
        else if (runtime.Issues.Count == 0)
        {
            sb.Append("RUNTIME CHECK (headless browser): OK — no JS errors, all screens open");
            sb.Append(runtime.SelfTestResults.Count > 0
                ? $", self-test {runtime.SelfTestResults.Count} rule(s) PASS."
                : ". (window.pocSelfTest() not defined — no per-rule assertions were executed.)");
            // Kịch bản FAIL không nằm trong runtime.Issues (PocUatCoverage gộp chúng theo kịch bản ở mục
            // SCENARIO ISSUES bên dưới) — nên ở đây phải nói đúng số PASS, không mặc định là tất cả.
            if (runtime.ScenarioResults.Count > 0)
                sb.Append($" End-to-end scenarios: {runtime.ScenarioResults.Count(PocCheckLine.IsPass)}/{runtime.ScenarioResults.Count} PASS.");
        }
        else
        {
            sb.AppendLine($"RUNTIME ISSUES (headless browser — fix these like the ISSUES above):");
            for (var i = 0; i < runtime.Issues.Count; i++)
                sb.AppendLine($"{i + 1}. {runtime.Issues[i]}");
            if (runtime.SelfTestResults.Count > 0)
                sb.AppendLine($"Self-test summary: {string.Join("; ", runtime.SelfTestResults)}");
            if (runtime.ScenarioResults.Count > 0)
                sb.Append($"End-to-end scenario summary: {string.Join("; ", runtime.ScenarioResults)}");
        }

        // Cổng KỊCH BẢN NGHIỆM THU (UAT): bộ kịch bản này sinh từ spec TRƯỚC khi POC được dựng và cũng chính
        // là checklist người dùng sẽ nghiệm thu — nên nó là đích ĐỘC LẬP với assertion agent tự viết. Runtime
        // chỉ trả SỰ KIỆN (dòng pocScenarios() + kết quả lái thật bằng click); PocUatCoverage gộp chúng theo
        // từng kịch bản thành MỘT issue, cộng một issue cho mỗi luồng end-to-end ngoài UAT đang FAIL.
        var scenarioIssues = PocUatCoverage.Check(
            _pocUat, runtime.Ran, runtime.ScenarioResults, runtime.UatDriveResults, PocTemplate.GetScriptBody(current));
        var uatIssues = PocUatCoverage.CheckUat(
            _pocUat, runtime.Ran, runtime.ScenarioResults, runtime.UatDriveResults, PocTemplate.GetScriptBody(current));
        if (scenarioIssues.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("SCENARIO ISSUES (kịch bản nghiệm thu người dùng sẽ chạy + luồng end-to-end — mỗi kịch bản gãy là MỘT mục gộp mọi tầng gãy của nó; fix như ISSUES ở trên):");
            for (var i = 0; i < scenarioIssues.Count; i++)
                sb.AppendLine($"{i + 1}. {scenarioIssues[i]}");
        }
        else if (_pocUat is { Scenarios.Count: > 0 })
        {
            sb.AppendLine();
            var driven = runtime.UatDriveResults.Count(x => x.Pass);
            sb.Append($"UAT (kịch bản nghiệm thu người dùng sẽ chạy): OK — {_pocUat.Scenarios.Count} kịch bản đều có mục tương ứng đang PASS");
            sb.Append(runtime.UatDriveResults.Count > 0
                ? $"; lái thật bằng click: {driven}/{runtime.UatDriveResults.Count} kịch bản thao tác được."
                : ".");
        }

        // NEO CHỈ CHỖ: mỗi bước kịch bản phải có một phần tử mang data-uat="{kịch bản}.{bước}". Kiểm TĨNH
        // (không cần browser) trên vùng POC_CONTENT — shell không mang neo nào nên xét cả file chỉ tổ nhận
        // nhầm chữ trong comment hướng dẫn của template.
        var pocContent = PocTemplate.GetContentBody(current);
        var anchorIssues = PocUatAnchors.Check(_pocUat, pocContent);
        // Vùng nội dung rỗng (agent chưa viết gì) ⇒ im lặng: cổng độ phủ màn hình đã la rồi, và một dòng
        // "NEO CHỈ CHỖ: OK" trên một POC trắng là báo cáo sai.
        if (_pocUat is { Scenarios.Count: > 0 } && !string.IsNullOrWhiteSpace(pocContent))
        {
            sb.AppendLine();
            if (anchorIssues.Count == 0)
            {
                var steps = _pocUat.Scenarios.Sum(x => x.Steps.Count);
                sb.Append($"NEO CHỈ CHỖ (data-uat): OK — {steps} bước nghiệm thu đều có phần tử tương ứng để trang review tô sáng.");
            }
            else
            {
                sb.AppendLine("NEO CHỈ CHỖ THIẾU (người nghiệm thu bấm vào bước mà POC không chỉ được chỗ — fix như ISSUES ở trên):");
                for (var i = 0; i < anchorIssues.Count; i++)
                    sb.AppendLine($"{i + 1}. {anchorIssues[i]}");
            }
        }

        // Nhất quán dữ liệu mẫu GIỮA CÁC MÀN HÌNH: cùng bản ghi, cùng cột, hai màn hai giá trị. Mỗi màn xét
        // riêng thì màn nào cũng hợp lệ, nên không cổng nào khác thấy được — còn người xem demo thì thấy ngay.
        var crossScreenIssues = PocCrossScreenConsistency.Check(runtime.ScreenTables);
        if (crossScreenIssues.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("CROSS-SCREEN DATA ISSUES (cùng bản ghi hiển thị khác nhau giữa các màn — fix như ISSUES ở trên):");
            for (var i = 0; i < crossScreenIssues.Count; i++)
                sb.AppendLine($"{i + 1}. {crossScreenIssues[i]}");
        }

        // Tầng VISUAL QA: đưa ảnh chụp từng màn hình cho agent UI/UX (vision) chấm bố cục/dữ liệu mẫu —
        // lớp khiếm khuyết mà scan chuỗi và self-test không thấy (màn hình trống, layout vỡ, sai ngôn ngữ).
        // Fail-open: không có agent vision / không ảnh ⇒ SKIPPED, không đổi hành vi cũ. Đây là lời gọi model
        // ĐẮT NHẤT của vòng audit (ảnh mọi màn hình), nên chỉ chạy khi kết quả của nó còn dùng được — xem
        // PlanVisualReview.
        var visualRan = false;
        IReadOnlyList<string> visualIssues = Array.Empty<string>();
        IReadOnlyList<string> visualWarnings = Array.Empty<string>();
        var contentHash = PocVerification.ContentHash(current);
        var previousVerification = PocVerification.TryLoad(CurrentWorkspacePath);
        var visualPlan = wantVisual && runtime.Screenshots.Count > 0
            ? PlanVisualReview(previousVerification, contentHash, runtime.Issues.Count, scenarioIssues.Count, audit.SpecScreens, audit.CoveredScreens)
            : VisualPlan.Skip;
        if (visualPlan == VisualPlan.Reuse)
        {
            visualRan = true;
            visualIssues = previousVerification!.VisualIssues;
            visualWarnings = previousVerification.VisualWarnings;
            sb.AppendLine();
            if (visualIssues.Count == 0 && visualWarnings.Count == 0)
            {
                sb.Append("VISUAL CHECK: OK — POC unchanged since the last screenshot review, which found no visual defects.");
            }
            else
            {
                sb.AppendLine("VISUAL CHECK: POC unchanged since the last screenshot review — its findings still apply.");
                AppendVisualFindings(sb, visualIssues, visualWarnings);
            }
        }
        else if (visualPlan == VisualPlan.Defer)
        {
            sb.AppendLine();
            sb.Append("VISUAL CHECK: DEFERRED — fix the RUNTIME / SCENARIO / screen-coverage issues above first; "
                + "the UI/UX designer reviews screenshots once the demo runs clean.");
        }
        else if (visualPlan == VisualPlan.Run)
        {
            var visual = await _pocVisualReviewer.ReviewAsync(
                _pocProjectId, _pocSpecRaw, runtime.Screenshots, _pocWorkflowRunId, RunCancellationToken);
            visualRan = visual.Ran;
            visualIssues = visual.Issues;
            visualWarnings = visual.Warnings;
            sb.AppendLine();
            if (!visual.Ran)
            {
                sb.Append($"VISUAL CHECK: SKIPPED — {visual.SkipReason}");
            }
            else if (visual.Issues.Count == 0 && visual.Warnings.Count == 0)
            {
                sb.Append("VISUAL CHECK (UI/UX designer reviewed screenshots): OK — no visual defects found.");
            }
            else
            {
                AppendVisualFindings(sb, visual.Issues, visual.Warnings);
            }
        }

        // HỒI QUY giữa các vòng audit: so với bản chụp vòng TRƯỚC (đọc ở trên, trước khi ghi đè) và tìm rule/kịch
        // bản từng PASS mà vòng này FAIL hoặc biến mất. Không có tầng này thì một bản sửa làm gãy thứ đang
        // chạy vẫn trông như "đang khá lên" — cả agent lẫn người review đều chỉ nhìn thấy vòng cuối.
        var regressions = PocVerification.DetectRegressions(
            previousVerification, runtime.SelfTestResults, runtime.ScenarioResults);

        if (regressions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("REGRESSIONS (đã PASS ở vòng kiểm TRƯỚC — bản sửa vừa rồi làm gãy; fix như ISSUES ở trên):");
            for (var i = 0; i < regressions.Count; i++)
                sb.AppendLine($"{i + 1}. {regressions[i]}");
        }

        // Lưu bản chụp kết quả vòng kiểm NÀY (ghi đè mỗi lần audit ⇒ file luôn là vòng cuối; bản cũ rơi
        // vào file lịch sử) cho panel "Máy đã tự kiểm" trên trang POC Review: người duyệt thấy rule/ví dụ/
        // kịch bản nào máy đã xác nhận pass và những issue nào còn lại nếu agent hết vòng sửa mà chưa sạch.
        // Cùng bản chụp này được trả thẳng cho cổng kịch bản nghiệm thu (AuditPocForGateAsync).
        var summary = new PocVerificationSummary
        {
            CheckedAtUtc = DateTime.UtcNow,
            SpecScreens = audit.SpecScreens,
            CoveredScreens = audit.CoveredScreens,
            OpenIssues = audit.Issues
                .Concat(runtime.Issues)
                .Concat(scenarioIssues)
                .Concat(anchorIssues)
                .Concat(crossScreenIssues)
                .Concat(visualIssues)
                .ToList(),
            SelfTestResults = runtime.SelfTestResults.ToList(),
            ScenarioResults = runtime.ScenarioResults.ToList(),
            UatTotal = _pocUat?.Scenarios.Count ?? 0,
            UatCovered = PocUatCoverage.CountPassing(_pocUat, runtime.ScenarioResults),
            UatIssues = uatIssues.ToList(),
            ScenarioResultsOutsideUat = PocUatCoverage.OutsideUat(_pocUat, runtime.ScenarioResults),
            UatDriveResults = runtime.UatDriveResults
                .Select(x => PocCheckLine.Format(x.Pass, x.Title, x.Detail))
                .ToList(),
            CrossScreenIssues = crossScreenIssues.ToList(),
            RuntimeRan = runtime.Ran,
            RuntimeSkipReason = runtime.SkipReason,
            VisualRan = visualRan,
            VisualWarnings = visualWarnings.ToList(),
            VisualIssues = visualIssues.ToList(),
            VisualContentHash = visualRan ? contentHash : null,
            Regressions = regressions
        };

        // Fail-open: lưu lỗi thì bỏ qua, không làm hỏng lượt audit của agent.
        try
        {
            await PocVerification.SaveAsync(CurrentWorkspacePath, summary, RunCancellationToken);
        }
        catch
        {
            // Bước phụ trợ cho trang review — không được chặn kết quả audit trả cho agent.
        }

        return (sb.ToString(), summary);
    }

    internal enum VisualPlan { Skip, Run, Reuse, Defer }

    /// <summary>
    /// Có gửi ảnh chụp cho agent UI/UX ở vòng audit này không. Lời gọi đó là phần đắt nhất của một vòng audit
    /// (ảnh mọi màn hình + spec), và ca JD Library 2026-11-26 chạy nó 4 lần cho một bản demo — có lần hai
    /// lượt liền nhau cách chưa tới một phút.
    /// <list type="bullet">
    ///   <item><b>Reuse</b> — vòng kiểm trước đã chấm ĐÚNG bản demo này (cùng dấu vân tay): kết quả vẫn đúng,
    ///         không chấm lại. Ca thường gặp: vòng audit cuối của agent rồi cổng UAT của worker audit lại một
    ///         bản không đổi.</item>
    ///   <item><b>Defer</b> — bản demo còn lỗi JS, kịch bản gãy hay thiếu màn hình của spec: vòng sửa kế
    ///         tiếp sẽ đổi chính các màn đó, ảnh chụp bây giờ chấm xong là bỏ. Chấm khi demo chạy sạch.</item>
    ///   <item><b>Run</b> — còn lại.</item>
    /// </list>
    /// Issue tĩnh (wiring, ngôn ngữ nhãn…) KHÔNG hoãn: chúng có thể còn tới vòng cuối, và hoãn theo chúng là
    /// bỏ hẳn tầng visual đúng ở những bản demo cần nó nhất.
    /// </summary>
    internal static VisualPlan PlanVisualReview(
        PocVerificationSummary? previous, string contentHash, int runtimeIssues, int scenarioIssues, int specScreens, int coveredScreens)
    {
        if (previous is { VisualRan: true } && previous.VisualContentHash == contentHash)
            return VisualPlan.Reuse;
        if (runtimeIssues > 0 || scenarioIssues > 0 || coveredScreens < specScreens)
            return VisualPlan.Defer;
        return VisualPlan.Run;
    }

    private static void AppendVisualFindings(System.Text.StringBuilder sb, IReadOnlyList<string> issues, IReadOnlyList<string> warnings)
    {
        if (issues.Count > 0)
        {
            sb.AppendLine("VISUAL ISSUES (UI/UX designer reviewed screenshots — fix these like the ISSUES above):");
            for (var i = 0; i < issues.Count; i++)
                sb.AppendLine($"{i + 1}. {issues[i]}");
        }
        if (warnings.Count > 0)
        {
            sb.AppendLine("VISUAL WARNINGS (fix if unintended):");
            for (var i = 0; i < warnings.Count; i++)
                sb.AppendLine($"{i + 1}. {warnings[i]}");
        }
    }

    /// <summary>
    /// Đường dẫn tuyệt đối của một đường dẫn TƯƠNG ĐỐI so với workspace, đã qua chốt chặn
    /// path-traversal + symlink-escape của <see cref="WorkspacePathResolver.GetSafeFullPath"/>.
    /// Public vì <see cref="CommandTools"/> dùng nó để giới hạn thư mục làm việc của một lệnh
    /// (agent chỉ đưa đường dẫn tương đối; chốt chặn phải là CÙNG MỘT chốt với các tool file,
    /// không phải một bản kiểm tra thứ hai viết lại).
    /// </summary>
    public string GetSafeFullPath(string relativePath)
    {
        return _workspacePathResolver.GetSafeFullPath(CurrentWorkspacePath, relativePath);
    }
    private void ValidateExtension(string fullPath)
    {
        var allowed = ToolAllowlists.ReadFileExtensions(_configuration);
        if (allowed.Length == 0) return;
        // Match the true file extension exactly (e.g. ".cs") and reject extensionless names, rather than
        // a loose suffix check on the whole file name.
        var ext = Path.GetExtension(fullPath);
        if (string.IsNullOrEmpty(ext) || !allowed.Any(x => x.Equals(ext, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"File extension is not allowed: {Path.GetFileName(fullPath)}");
    }
    private void EnsureWorkspace()
    {
        if (string.IsNullOrWhiteSpace(CurrentWorkspacePath)) throw new InvalidOperationException("Workspace is not initialized.");
    }
}

/// <summary>Một chỗ sửa trong <see cref="WorkspaceTools.FixPocAndAudit"/>: đoạn cần tìm (khớp đúng một chỗ) và đoạn thay thế.</summary>
public record PocEdit(string Find, string? Replace);

/// <summary>One file to write in a <see cref="WorkspaceTools.WriteFiles"/> batch: a relative path and its full contents.</summary>
public record FileWrite(string Path, string Content);
