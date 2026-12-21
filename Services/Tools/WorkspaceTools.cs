using System.ComponentModel;
using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Settings;

namespace ICOGenerator.Services.Tools;

/// <summary>
/// Tool file chung của workspace (ghi, đọc, liệt kê, tìm, thay) + ngữ cảnh của LƯỢT chạy (gốc workspace,
/// cancellation, progress sink) mà các tool khác cùng scope đọc lại: <see cref="CommandTools"/>,
/// <see cref="GitTools"/>, <see cref="PocTools"/>. Bộ tool POC nằm ở <see cref="PocTools"/>.
/// </summary>
public class WorkspaceTools
{
    private readonly IConfiguration _configuration;
    private readonly WorkspacePathResolver _workspacePathResolver;

    public WorkspaceTools(IConfiguration configuration, WorkspacePathResolver workspacePathResolver)
    {
        _configuration = configuration;
        _workspacePathResolver = workspacePathResolver;
    }
    public string CurrentWorkspacePath { get; private set; } = string.Empty;

    // Ambient cancellation for the current agent run, shared with long-running tools (e.g. CommandTools)
    // so a workflow cancel / app shutdown actually stops a spawned process instead of waiting out the timeout.
    public CancellationToken RunCancellationToken { get; private set; } = CancellationToken.None;

    // Progress sink của LƯỢT chạy hiện tại (AgentRunService set như SetRunCancellation) — để các tool POC
    // tường thuật milestone "đã dựng màn hình X" cho người dùng trong lúc chờ, thay vì chỉ feed token câm.
    // Null ngoài một agent run (unit test dựng tay) ⇒ không phát gì.
    internal Action<string, string, string?>? ProgressSink { get; private set; }

    // Tăng mỗi lần một lượt chạy đăng ký progress sink — PocTools reset bộ đếm màn hình khi số này đổi.
    internal int ProgressRun { get; private set; }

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
    // Mỗi lần gọi là một lượt mới (ProgressRun tăng) ⇒ PocTools đếm lại màn hình từ đầu.
    public void SetProgressSink(Action<string, string, string?>? sink)
    {
        ProgressSink = sink;
        ProgressRun++;
    }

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
    //   phí, và nó gần như không bao giờ là chỗ agent cần sửa. Trần 4 MB chứ không 1 MB: bản demo POC tự chứa
    //   (Bootstrap + icon font + vỏ nhúng thẳng) đã nặng ~1,2 MB — ở trần cũ SearchInFiles bỏ qua chính file agent
    //   đang sửa và trả "No match" cho cả script nghiệp vụ của nó (ca E2E "Bosch Connect", poc-demo.html 1,22 MB).
    // - số file quét: chặn thời gian chạy trên workspace đã build (node_modules/bin/obj đã bị lọc,
    //   nhưng một skeleton Angular vẫn còn vài nghìn file nguồn).
    // - số dòng khớp MỖI FILE: một từ khoá phổ biến ("Id") khớp 400 dòng trong một file sẽ đẩy hết các
    //   file còn lại ra khỏi kết quả — mà chính bề RỘNG mới là thứ agent cần để biết nên mở file nào.
    private const long MaxSearchableFileBytes = 4 * 1024 * 1024;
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
    internal void EnsureWorkspace()
    {
        if (string.IsNullOrWhiteSpace(CurrentWorkspacePath)) throw new InvalidOperationException("Workspace is not initialized.");
    }
}

/// <summary>One file to write in a <see cref="WorkspaceTools.WriteFiles"/> batch: a relative path and its full contents.</summary>
public record FileWrite(string Path, string Content);
