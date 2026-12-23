using System.Text;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Repositories;
using ICOGenerator.Services.Tools;

namespace ICOGenerator.Services.Builds;

/// <summary>Kết quả một lượt chấm của cổng biên dịch.</summary>
/// <param name="Verdict">Kết luận máy-đọc-được, cũng là dòng nối vào cuối <c>AgentTask.Output</c>.</param>
/// <param name="Report">Báo cáo markdown đầy đủ (đã ghi ra <c>04_Implementation/build-report.md</c>).</param>
/// <param name="Summary">Một dòng cho mốc tiến độ trên UI.</param>
public record BuildVerificationResult(BuildVerdict Verdict, string Report, string Summary);

/// <summary>
/// CỔNG BIÊN DỊCH của bước Implementation: sau khi Developer báo xong, app TỰ chạy build trên chính
/// code vừa sinh và tự kết luận.
/// <para>
/// Vì sao phải là app chạy chứ không phải agent: prompt bước Implementation chỉ *khuyến khích*
/// (“nếu môi trường cho phép, dùng tool chạy lệnh build để xác nhận”), nên "code có biên dịch được
/// không" trước đây hoàn toàn phụ thuộc việc model có tự nguyện chạy build hay không — và nếu nó
/// không chạy thì không tầng nào phát hiện. Bước Testing cũng chỉ *có thể* build, còn
/// <see cref="Workflows.TestVerdictParser"/> coi verdict không rõ là PASS. Hệ quả: một dự án không
/// biên dịch nổi vẫn đi hết pipeline tới Pull Request mà không có chốt nào đỏ lên.
/// </para>
/// <para>
/// Đây là bản sao cho code thật của thứ bước POC đã có từ lâu (<c>AuditPocContent</c> +
/// <c>PlaywrightPocRuntimeChecker</c>): một tầng KIỂM BẰNG MÁY, độc lập với lời tự khai của agent.
/// </para>
/// <para>
/// FAIL-OPEN có chủ đích ở hai chỗ: không dò ra dự án nào để build, và bước cài phụ thuộc hỏng
/// (<c>npm install</c> trượt thường là mạng/registry, không phải code) ⇒ trả
/// <see cref="BuildVerdict.Skipped"/>. Chốt chặn này chỉ được phép chặn khi nó thật sự đo được cái gì.
/// </para>
/// </summary>
public class ImplementationBuildVerifier
{
    private readonly CommandTools _commandTools;
    private readonly WorkspaceTools _workspaceTools;
    private readonly WorkspacePathResolver _pathResolver;
    private readonly ILogger<ImplementationBuildVerifier> _logger;
    private readonly GeneratedAppRuntimeVerifier? _runtime;

    public ImplementationBuildVerifier(
        CommandTools commandTools,
        WorkspaceTools workspaceTools,
        WorkspacePathResolver pathResolver,
        ILogger<ImplementationBuildVerifier> logger,
        GeneratedAppRuntimeVerifier? runtime = null)
    {
        _commandTools = commandTools;
        _workspaceTools = workspaceTools;
        _pathResolver = pathResolver;
        _logger = logger;
        _runtime = runtime;
    }

    public async Task<BuildVerificationResult> VerifyAsync(
        string projectKey,
        IReadOnlyList<ProjectRepositorySlot> slots,
        Action<string, string, string?>? onProgress = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<UatScenario>? uatScenarios = null)
    {
        // Cùng instance scoped mà agent run vừa dùng, nhưng set lại cho tường minh: cổng này cũng chạy
        // được ngoài một agent run (task BuildFix đầu vòng), và CommandTools giải mọi đường dẫn tương
        // đối theo CurrentWorkspacePath.
        _workspaceTools.SetWorkspace(projectKey);
        _workspaceTools.SetRunCancellation(cancellationToken);

        var workspaceRoot = _pathResolver.GetProjectWorkspacePath(projectKey);
        var commands = BuildCommandPlanner.Plan(workspaceRoot, slots);

        if (commands.Count == 0)
        {
            const string reason = "Nothing to build was found in `04_Implementation/src` (no `.sln`/`.csproj`, and no `package.json` with a `build` script).";
            return await FinishAsync(projectKey, BuildVerdict.Skipped, reason, [], cancellationToken);
        }

        var steps = new List<StepOutcome>();
        var verdict = BuildVerdict.Pass;
        string summary = $"Build and tests are clean ({commands.Count} commands).";

        foreach (var command in commands)
        {
            onProgress?.Invoke("build", $"Build check: running `{string.Join(' ', command.Args)}` in `{command.WorkingDirectory}`…", null);

            var result = await _commandTools.RunArgsAsync(command.Args, command.WorkingDirectory, _commandTools.BuildTimeoutSeconds);
            steps.Add(new StepOutcome(command, result.Succeeded, result.Output));

            if (result.Succeeded)
                continue;

            // Cài phụ thuộc hỏng = không kết luận được gì về CODE, nên dừng lượt chấm với SKIPPED thay
            // vì giao Developer đi sửa một lỗi nằm ngoài tầm với của nó.
            if (command.IsInstall)
            {
                verdict = BuildVerdict.Skipped;
                // "npm hỏng trên máy chủ" (npm không hợp phiên bản Node…) khác hẳn "mạng chập chờn": thử lại không
                // bao giờ hết, và mọi dự án có frontend đều đi qua mà không được kiểm — phải nói đúng tên.
                var probe = await _commandTools.RunArgsAsync(["npm", "--version"], command.WorkingDirectory, 60);
                summary = probe.Succeeded
                    ? $"The code was not checked: `{command.Label}` could not run (usually the network or the package registry)."
                    : "The code was not checked: `npm` is broken on the server (usually npm and Node versions do not match). An administrator must fix Node/npm — until then no project with a frontend is checked.";
                _logger.LogWarning("Build gate skipped for workspace {ProjectKey}: dependency install step {Label} failed.", projectKey, command.Label);
                break;
            }

            verdict = BuildVerdict.Fail;
            summary = command.IsTest
                ? $"The build is clean, but the automated tests failed at `{command.Label}`."
                : $"The build failed at `{command.Label}`.";
            break; // lỗi đầu tiên đã đủ để giao lại — chạy nốt các lệnh sau chỉ tốn thời gian.
        }

        // Biên dịch sạch rồi mới chạy thử được: khởi động ứng dụng thật và lái bộ kịch bản nghiệm thu.
        AppRuntimeResult? runtime = null;
        if (verdict == BuildVerdict.Pass && _runtime != null)
        {
            runtime = await _runtime.VerifyAsync(workspaceRoot, slots.Select(s => s.RelativePath).ToList(),
                uatScenarios ?? [], onProgress, cancellationToken);
            summary += " " + runtime.Summary;
        }

        return await FinishAsync(projectKey, verdict, summary, steps, cancellationToken, runtime);
    }

    private async Task<BuildVerificationResult> FinishAsync(
        string projectKey, BuildVerdict verdict, string summary, IReadOnlyList<StepOutcome> steps,
        CancellationToken cancellationToken, AppRuntimeResult? runtime = null)
    {
        var report = BuildReport(verdict, summary, steps);
        if (runtime != null)
            report = report.TrimEnd() + Environment.NewLine + Environment.NewLine + runtime.Report + Environment.NewLine;
        await TryWriteReportAsync(projectKey, report, cancellationToken);
        // Ứng dụng chạy mà gãy cũng quay lại Developer như biên dịch hỏng — cùng chu trình, cùng trần vòng.
        return new BuildVerificationResult(
            runtime?.Verdict == BuildVerdict.Fail ? BuildVerdict.Fail : verdict, report, summary);
    }

    private static string BuildReport(BuildVerdict verdict, string summary, IReadOnlyList<StepOutcome> steps)
    {
        var sb = new StringBuilder();
        sb.AppendLine(BuildVerdictParser.ReportHeading);
        sb.AppendLine();
        sb.AppendLine(BuildVerdictParser.Format(verdict));
        sb.AppendLine();
        sb.AppendLine(summary);

        foreach (var step in steps)
        {
            sb.AppendLine();
            sb.AppendLine($"### {step.Command.Label} — {(step.Succeeded ? "OK" : "THẤT BẠI")}");
            sb.AppendLine($"Lệnh: `{string.Join(' ', step.Command.Args)}` (thư mục `{step.Command.WorkingDirectory}`)");
            if (step.Succeeded)
                continue;

            sb.AppendLine();
            sb.AppendLine("```");
            sb.AppendLine(BuildOutputDigest.Extract(step.Output));
            sb.AppendLine("```");
        }

        // Lặp lại dòng kết luận ở CUỐI, không chỉ ở đầu. Lý do là ở phía ĐỌC: khối này được nối vào
        // AgentTask.Output — để dòng kết luận nằm cuối thì người đọc báo cáo dài cũng thấy kết luận mà không phải cuộn ngược, đúng khuôn
        // "VERDICT: PASS/FAIL là DÒNG CUỐI" mà Tester đã dùng. Parser lấy lần khớp cuối nên hai lần
        // xuất hiện cùng giá trị là vô hại.
        if (steps.Any(x => !x.Succeeded))
        {
            sb.AppendLine();
            sb.AppendLine(BuildVerdictParser.Format(verdict));
        }

        return sb.ToString().TrimEnd();
    }

    // Báo cáo là BẰNG CHỨNG ở cổng duyệt (người duyệt mở được đúng lỗi mà máy thấy) và là chỗ task sửa
    // lỗi đọc thêm khi phần digest trong prompt chưa đủ. Fail-open: ghi lỗi thì chỉ log — một cổng chấm
    // xong rồi không được phép làm gãy cả run chỉ vì không ghi nổi một file markdown.
    private async Task TryWriteReportAsync(string projectKey, string report, CancellationToken cancellationToken)
    {
        try
        {
            var folder = _pathResolver.GetPhasePath(projectKey, "04_Implementation");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, BuildVerdictParser.ReportFileName), report, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write {FileName} for workspace {ProjectKey}.", BuildVerdictParser.ReportFileName, projectKey);
        }
    }

    private sealed record StepOutcome(BuildCommand Command, bool Succeeded, string Output);
}
