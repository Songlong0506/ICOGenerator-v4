namespace ICOGenerator.Services.Builds;

/// <summary>Kết luận của cổng biên dịch cho một task Implementation/BuildFix.</summary>
public enum BuildVerdict
{
    Pass,
    Fail,
    /// <summary>Không có gì để build (không dò ra dự án), hoặc bước cài phụ thuộc hỏng vì lý do hạ tầng.</summary>
    Skipped
}

/// <summary>
/// Dòng <c>BUILD: PASS|FAIL|SKIPPED</c> mà cổng biên dịch nối vào cuối <c>AgentTask.Output</c>, và đường
/// bóc khối báo cáo đó ra khỏi output.
/// <para>
/// Khác <see cref="Workflows.TestVerdictParser"/> ở một điểm quan trọng: dòng này do CHÍNH APP ghi
/// (kết quả của một tiến trình <c>dotnet build</c>/<c>npm run build</c> thật), không phải do model tự
/// khai. Nó tồn tại để bước Tech Lead review đọc lại kết quả ấy trong phần bàn giao sau khi task kết thúc.
/// </para>
/// </summary>
public static class BuildVerdictParser
{
    /// <summary>Tiêu đề khối kết quả nối vào cuối output — mốc để người đọc nhận ra phần của cổng build.</summary>
    public const string ReportHeading = "## Kết quả cổng biên dịch";

    /// <summary>Tên file báo cáo build trong thư mục <c>04_Implementation</c> của workspace.</summary>
    public const string ReportFileName = "build-report.md";

    /// <summary>Dựng dòng kết luận để nối vào output.</summary>
    public static string Format(BuildVerdict verdict) => $"BUILD: {verdict.ToString().ToUpperInvariant()}";

    /// <summary>Dòng kết luận của phần CHẠY THỬ ứng dụng (<see cref="GeneratedAppRuntimeVerifier"/>).</summary>
    public static string FormatRuntime(BuildVerdict verdict) => $"RUNTIME: {verdict.ToString().ToUpperInvariant()}";

    /// <summary>Kết luận đầu tiên của phần <paramref name="kind"/> ("BUILD" hoặc "RUNTIME"); null khi báo cáo không có phần đó.</summary>
    public static BuildVerdict? ReadVerdict(string? report, string kind)
    {
        var line = Lines(report).FirstOrDefault(l => l.StartsWith(kind + ": ", StringComparison.Ordinal));
        return line != null && Enum.TryParse<BuildVerdict>(line[(kind.Length + 2)..], ignoreCase: true, out var verdict) ? verdict : null;
    }

    /// <summary>Câu tóm tắt đứng ngay sau dòng kết luận của phần <paramref name="kind"/>; rỗng khi không có.</summary>
    public static IReadOnlyList<string> ReadSummary(string? report, string kind) =>
        Lines(report).SkipWhile(l => !l.StartsWith(kind + ": ", StringComparison.Ordinal)).Skip(1)
            .Where(l => l.Length > 0).Take(1).ToList();

    private static IEnumerable<string> Lines(string? report) => (report ?? string.Empty).Split('\n').Select(l => l.Trim());

    /// <summary>
    /// Bỏ khối báo cáo mà cổng biên dịch đã nối vào một output, giữ lại phần BÀN GIAO do agent viết.
    /// <para>
    /// Dùng khi chở tóm tắt bàn giao của bước Implementation qua một vòng sửa lỗi biên dịch: chở kèm cả
    /// báo cáo cũ thì bước Tech Lead review đọc được một khối "BUILD: FAIL" đã lỗi thời ngay bên cạnh
    /// khối "BUILD: PASS" mới.
    /// </para>
    /// </summary>
    public static string StripReport(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return string.Empty;

        var index = output.IndexOf(ReportHeading, StringComparison.Ordinal);
        return (index < 0 ? output : output[..index]).TrimEnd();
    }
}
