using System.Text.Encodings.Web;
using System.Text.Json;

namespace ICOGenerator.Services.Poc;

/// <summary>
/// Bản chụp kết quả VÒNG KIỂM CUỐI của AuditPocContent (tĩnh + runtime + visual), lưu cạnh
/// poc-demo.html để trang POC Review cho người duyệt thấy "máy đã tự kiểm được gì" — số rule pass/fail
/// và NHỮNG ISSUE CÒN LẠI nếu agent hết 3 vòng audit mà chưa sạch. Trước
/// đây các kết quả này chỉ agent thấy trong vòng sửa rồi vứt đi, người review phải tự dò lại từ đầu.
/// </summary>
public sealed class PocVerificationSummary
{
    public DateTime CheckedAtUtc { get; set; }

    /// <summary>Số màn hình spec yêu cầu / đã phủ (từ audit tĩnh; 0/0 khi spec không parse được).</summary>
    public int SpecScreens { get; set; }
    public int CoveredScreens { get; set; }

    /// <summary>MỌI issue còn lại ở vòng audit cuối (tĩnh + runtime + visual). Rỗng = audit sạch.</summary>
    public List<string> OpenIssues { get; set; } = new();

    /// <summary>Từng dòng "PASS/FAIL BR-n — chi tiết" của window.pocSelfTest() (rỗng nếu không chạy/không định nghĩa).</summary>
    public List<string> SelfTestResults { get; set; } = new();

    /// <summary>Từng dòng "PASS/FAIL &lt;tên luồng&gt; — chi tiết" của window.pocScenarios().</summary>
    public List<string> ScenarioResults { get; set; } = new();

    /// <summary>
    /// Kịch bản NGHIỆM THU (UAT) sinh từ spec trước khi dựng POC: tổng số và số kịch bản đã có mục PASS
    /// tương ứng trong <c>pocScenarios()</c>. Đây là thước đo "POC có demo được đúng thứ người dùng sắp
    /// bấm thử không" — độc lập với assertion do chính agent dựng POC viết ra.
    /// </summary>
    public int UatTotal { get; set; }
    public int UatCovered { get; set; }

    /// <summary>
    /// Các kịch bản UAT CHƯA ĐẠT ở vòng kiểm này — mỗi kịch bản gãy một dòng, gộp mọi tầng gãy của nó (không có
    /// mục / mục FAIL trong <c>pocScenarios()</c>, bấm thử không được), xem <see cref="PocUatCoverage.CheckUat"/>.
    /// Cũng đã nằm trong <see cref="OpenIssues"/>; tách riêng vì cổng kịch bản nghiệm thu ở worker
    /// (<see cref="Poc.PocUatGate"/>) chỉ chặn trên đúng tập này, và <see cref="OpenIssues"/> đã trộn
    /// mọi tầng nên không tách ngược lại được. Rỗng ở file ghi trước khi có trường này.
    /// </summary>
    public List<string> UatIssues { get; set; } = new();

    /// <summary>
    /// Các dòng của <see cref="ScenarioResults"/> KHÔNG ứng với kịch bản UAT nào — luồng end-to-end agent tự
    /// đặt thêm (xem <see cref="PocUatCoverage.OutsideUat"/>). <c>null</c> ở file ghi trước khi có trường
    /// này; đọc qua <see cref="GetScenariosOutsideUat"/> thay vì đọc thẳng.
    /// </summary>
    public List<string>? ScenarioResultsOutsideUat { get; set; }

    /// <summary>
    /// Luồng end-to-end ngoài bộ UAT. File cũ không có trường riêng: không có UAT thì mọi dòng đều "ngoài
    /// UAT"; có UAT thì không tách lại được (không còn tiêu đề kịch bản để khớp) ⇒ <c>null</c> = chưa đo.
    /// </summary>
    public IReadOnlyList<string>? GetScenariosOutsideUat() =>
        ScenarioResultsOutsideUat ?? (UatTotal == 0 ? ScenarioResults : null);

    /// <summary>
    /// Từng dòng "PASS/FAIL &lt;kịch bản&gt; — chi tiết" của lượt LÁI THẬT bằng click trong trình duyệt
    /// headless (tìm nút theo nhãn trong kịch bản → bấm → xem màn hình có đổi không). Rỗng khi không có
    /// browser hoặc không có kịch bản nào.
    /// </summary>
    public List<string> UatDriveResults { get; set; } = new();

    /// <summary>Dữ liệu mẫu lệch nhau giữa các màn hình (cùng bản ghi, cùng cột, hai giá trị) — rỗng = nhất quán.</summary>
    public List<string> CrossScreenIssues { get; set; } = new();

    /// <summary>Tầng runtime (headless browser) có thật sự chạy không; không chạy thì vì sao.</summary>
    public bool RuntimeRan { get; set; }
    public string? RuntimeSkipReason { get; set; }

    /// <summary>Tầng Visual QA (agent UI/UX chấm ảnh) có chạy không + cảnh báo còn lại (issue visual đã gộp vào OpenIssues).</summary>
    public bool VisualRan { get; set; }
    public List<string> VisualWarnings { get; set; } = new();

    /// <summary>
    /// Issue của tầng Visual QA (cũng đã gộp vào <see cref="OpenIssues"/>) và dấu vân tay của ĐÚNG bản demo
    /// được chấm — vòng audit sau trên một bản demo y nguyên dùng lại kết quả này thay vì gửi lại ảnh cho
    /// agent UI/UX (xem <see cref="PocVerification.ContentHash"/>).
    /// </summary>
    public List<string> VisualIssues { get; set; } = new();
    public string? VisualContentHash { get; set; }

    /// <summary>
    /// Điểm thiết kế từng màn của lượt Visual QA (thang senior designer: thứ bậc, căn lề, mật độ, nhất quán).
    /// Màn dưới chuẩn đã nằm trong <see cref="VisualWarnings"/>; danh sách đầy đủ ở đây cho trang POC Review.
    /// File của bản cũ không có trường này ⇒ rỗng.
    /// </summary>
    public List<PocDesignScore> DesignScores { get; set; } = new();

    /// <summary>
    /// HỒI QUY so với vòng kiểm liền trước: những rule/kịch bản đã từng PASS mà vòng này FAIL (hoặc biến
    /// mất). Đây là lớp lỗi mà một bản chụp "chỉ vòng cuối" không thể thấy — agent sửa issue của vòng
    /// trước rồi vô tình làm gãy thứ đang chạy, và cả người review lẫn agent đều tưởng POC đang khá lên.
    /// </summary>
    public List<string> Regressions { get; set; } = new();
}

/// <summary>
/// Ghi/đọc <see cref="PocVerificationSummary"/> dưới dạng JSON trong workspace. File chính luôn phản ánh
/// vòng kiểm MỚI NHẤT; bản của các vòng trước được đẩy sang file LỊCH SỬ (capped) để so được vòng này với
/// vòng trước và bắt HỒI QUY (rule từng PASS nay FAIL) — thứ mà bản chụp "chỉ vòng cuối" không thể thấy.
/// Fail-open cả hai chiều: lưu lỗi không làm hỏng lượt audit của agent, đọc lỗi/thiếu file thì trang
/// review đơn giản là không có panel.
/// </summary>
public static class PocVerification
{
    /// <summary>Số vòng kiểm cũ được giữ lại — đủ để nhìn xu hướng qua các vòng sửa, không phình workspace.</summary>
    private const int MaxHistoryEntries = 10;

    // File này để NGƯỜI mở ra đọc (dò vì sao POC fail) — encoder mặc định escape mọi ký tự tiếng Việt và
    // dấu nháy/</> thành \uXXXX khiến nội dung issue không đọc nổi. Relaxed giữ nguyên ký tự; an toàn vì
    // file chỉ được đọc lại bằng JsonSerializer, không nhúng thẳng vào HTML.
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Cạnh poc-demo.html để đi cùng vòng đời POC (dựng lại POC ⇒ audit lại ⇒ file được ghi đè theo).
    public static string GetPath(string workspacePath) =>
        Path.Combine(workspacePath, "04_Implementation", "poc-verification.json");

    public static string GetHistoryPath(string workspacePath) =>
        Path.Combine(workspacePath, "04_Implementation", "poc-verification-history.json");

    /// <summary>Dấu vân tay nội dung <c>poc-demo.html</c> — "bản demo này đã được chấm hình ảnh chưa".</summary>
    public static string ContentHash(string pocHtml) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pocHtml)));

    public static async Task SaveAsync(string workspacePath, PocVerificationSummary summary, CancellationToken cancellationToken = default)
    {
        var path = GetPath(workspacePath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        // Vòng trước (nếu có) rơi vào lịch sử TRƯỚC khi bị ghi đè — đọc lại được để so xu hướng.
        var previous = TryLoad(workspacePath);
        if (previous != null)
        {
            var history = TryLoadHistory(workspacePath);
            history.Add(previous);
            if (history.Count > MaxHistoryEntries)
                history.RemoveRange(0, history.Count - MaxHistoryEntries);
            await File.WriteAllTextAsync(
                GetHistoryPath(workspacePath), JsonSerializer.Serialize(history, SerializerOptions), cancellationToken);
        }

        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(summary, SerializerOptions), cancellationToken);
    }

    public static PocVerificationSummary? TryLoad(string workspacePath)
    {
        try
        {
            var path = GetPath(workspacePath);
            if (!File.Exists(path))
                return null;
            return JsonSerializer.Deserialize<PocVerificationSummary>(File.ReadAllText(path));
        }
        catch
        {
            // File hỏng/không đọc được ⇒ coi như chưa có kết quả tự kiểm — panel tự ẩn.
            return null;
        }
    }

    public static List<PocVerificationSummary> TryLoadHistory(string workspacePath)
    {
        try
        {
            var path = GetHistoryPath(workspacePath);
            if (!File.Exists(path))
                return new List<PocVerificationSummary>();
            return JsonSerializer.Deserialize<List<PocVerificationSummary>>(File.ReadAllText(path))
                   ?? new List<PocVerificationSummary>();
        }
        catch
        {
            return new List<PocVerificationSummary>();
        }
    }

    /// <summary>
    /// Xoá kết quả tự kiểm + lịch sử. Gọi khi POC được DỰNG LẠI TỪ ĐẦU (re-seed template ở một lượt
    /// PocPreview không phải revision): kết quả của bản POC cũ không so được với bản mới, để lại chỉ sinh
    /// ra "hồi quy" giả cho một thứ không còn tồn tại.
    /// </summary>
    public static void Reset(string workspacePath)
    {
        foreach (var path in new[] { GetPath(workspacePath), GetHistoryPath(workspacePath) })
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Không xoá được (file đang mở) ⇒ bỏ qua: cùng lắm là một dòng hồi quy thừa ở vòng đầu.
            }
        }
    }

    /// <summary>
    /// So kết quả vòng NÀY với vòng liền trước và trả về các dòng HỒI QUY: mục từng PASS mà nay FAIL, hoặc
    /// từng PASS mà nay biến mất khỏi bộ kiểm (agent xoá assertion thay vì sửa logic — đúng cái mẹo mà
    /// prompt POC cấm). Mục mới xuất hiện FAIL không tính là hồi quy: nó đã nằm trong ISSUES thường.
    /// </summary>
    public static List<string> DetectRegressions(
        PocVerificationSummary? previous,
        IReadOnlyList<string> currentSelfTests,
        IReadOnlyList<string> currentScenarios)
    {
        var regressions = new List<string>();
        if (previous == null)
            return regressions;

        Collect(previous.SelfTestResults, currentSelfTests, "Business rule");
        Collect(previous.ScenarioResults, currentScenarios, "Kịch bản end-to-end");
        return regressions;

        void Collect(IReadOnlyList<string> before, IReadOnlyList<string> after, string label)
        {
            var afterByName = after
                .Select(SplitResultLine)
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Pass, StringComparer.OrdinalIgnoreCase);
            var skippedNow = after.Where(PocCheckLine.IsSkip).Select(PocCheckLine.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var (name, passedBefore) in before.Select(SplitResultLine))
            {
                if (!passedBefore)
                    continue;
                if (!afterByName.TryGetValue(name, out var passesNow))
                    regressions.Add($"{label} '{name}' đã PASS ở vòng kiểm trước nhưng vòng này KHÔNG CÒN được kiểm — khôi phục assertion đó (xoá assertion không phải là cách sửa).");
                else if (skippedNow.Contains(name))
                    regressions.Add($"{label} '{name}' đã PASS ở vòng kiểm trước nhưng vòng này khai là không thể hiện trong demo — khôi phục phép kiểm (khai skipped không phải là cách sửa).");
                else if (!passesNow)
                    regressions.Add($"{label} '{name}' đã PASS ở vòng kiểm trước nhưng vòng này FAIL — bản sửa vừa rồi làm gãy thứ đang chạy, sửa lại cho cả hai cùng pass.");
            }
        }
    }

    /// <summary>
    /// Chiều NGƯỢC LẠI của <see cref="DetectRegressions"/>: những gì vòng này SỬA ĐƯỢC so với vòng trước —
    /// rule/kịch bản từ FAIL thành PASS, mục kiểm mới xuất hiện và đang PASS, và số điểm chưa đạt đã giảm.
    ///
    /// <para>
    /// Người review vòng thứ hai trở đi không có cách nào biết "lần sửa vừa rồi đụng vào những gì" nên
    /// phải rà lại toàn bộ bản demo từ đầu — trong khi hệ thống đã có sẵn dữ liệu để trả lời. Đây là danh
    /// sách để họ nhìn đúng chỗ vừa thay đổi.
    /// </para>
    /// </summary>
    public static List<string> DetectFixes(PocVerificationSummary? previous, PocVerificationSummary current)
    {
        var fixes = new List<string>();
        if (previous == null || current == null)
            return fixes;

        Collect(previous.SelfTestResults, current.SelfTestResults, "Business rule");
        Collect(previous.ScenarioResults, current.ScenarioResults, "Kịch bản end-to-end");
        // Kịch bản chỉ chấm được một phần thì chưa biết phần sau đã chạy đúng chưa — không kể là đã sửa.
        Collect(previous.UatDriveResults, current.UatDriveResults.Where(line => !PocCheckLine.IsPartial(line)).ToList(), "Kịch bản nghiệm thu (bấm thử)");

        if (previous.CrossScreenIssues.Count > 0 && current.CrossScreenIssues.Count == 0)
            fixes.Add("Dữ liệu mẫu giữa các màn hình: đã khớp lại (vòng trước còn lệch).");

        if (current.CoveredScreens > previous.CoveredScreens)
            fixes.Add($"Độ phủ màn hình: {previous.CoveredScreens} → {current.CoveredScreens}/{current.SpecScreens} màn theo spec.");

        var closed = previous.OpenIssues.Count - current.OpenIssues.Count;
        if (closed > 0)
            fixes.Add($"Số điểm máy báo chưa đạt: {previous.OpenIssues.Count} → {current.OpenIssues.Count} ({closed} điểm đã được xử lý).");

        return fixes;

        void Collect(IReadOnlyList<string> before, IReadOnlyList<string> after, string label)
        {
            var beforeByName = before
                .Select(SplitResultLine)
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Pass, StringComparer.OrdinalIgnoreCase);

            foreach (var (name, passesNow) in after.Select(SplitResultLine))
            {
                if (!passesNow)
                    continue;
                if (!beforeByName.TryGetValue(name, out var passedBefore))
                    fixes.Add($"{label} '{name}': mới được kiểm ở vòng này và đang PASS.");
                else if (!passedBefore)
                    fixes.Add($"{label} '{name}': FAIL ở vòng trước → PASS ở vòng này.");
            }
        }
    }

    // "PASS BR-3 — chi tiết…" → (Name: "BR-3", Pass: true). Định dạng do PocRuntimeChecker dựng; dùng
    // chung cho cả hai chiều so sánh để hai bên không bao giờ tách tên theo hai kiểu khác nhau.
    private static (string Name, bool Pass) SplitResultLine(string line)
        => (PocCheckLine.Name(line), PocCheckLine.IsPass(line));
}
