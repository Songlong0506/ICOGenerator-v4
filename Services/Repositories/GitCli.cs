using System.Diagnostics;
using ICOGenerator.Services.Common;

namespace ICOGenerator.Services.Repositories;

/// <summary>
/// Chạy một lệnh <c>git</c> ở TẦNG HẠ TẦNG — tức các lệnh do CHÍNH hệ thống phát ra khi chuẩn bị
/// workspace (clone repo dự án, clone skeleton, đặt remote), KHÔNG phải lệnh do agent gọi.
/// <para>
/// Vì sao không đi qua <see cref="Tools.CommandTools"/> như tool của agent: các lệnh ở đây chạy TRƯỚC
/// khi agent (và <c>WorkspaceTools.CurrentWorkspacePath</c>) được khởi tạo, và tham số của chúng do
/// cấu hình/DB sinh ra chứ không do model sinh ra — nên chúng không cần allowlist theo prefix, chỉ cần
/// đúng một điều: không bao giờ đi qua shell. Mọi đối số vào thẳng
/// <see cref="ProcessStartInfo.ArgumentList"/>.
/// </para>
/// </summary>
internal static class GitCli
{
    /// <summary>
    /// Trần thời gian mặc định cho MỘT lệnh git hạ tầng. Clone repo dự án/template qua mạng nội bộ chậm vẫn dư
    /// sức; quá mức này gần như chắc chắn là treo (proxy, remote không trả lời) — kill để task seed báo lỗi thay
    /// vì đứng im mãi.
    /// </summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    public static async Task<(int ExitCode, string Output)> RunAsync(
        IReadOnlyList<string> args, string? workingDirectory, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo { FileName = "git" };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
            psi.WorkingDirectory = workingDirectory;

        // Tài khoản Git của dự án (ProjectGitSettings.CredentialEnvironment) — đi qua môi trường, không
        // bao giờ qua đối số. ProcessRunner tự tắt prompt nhập mật khẩu (GIT_TERMINAL_PROMPT=0).
        if (environment is not null)
            foreach (var (key, value) in environment)
                psi.Environment[key] = value;

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        var limit = timeout ?? DefaultTimeout;
        var result = await ProcessRunner.RunAsync(psi, limit, cancellationToken);
        if (!result.Started)
            throw new InvalidOperationException("Không khởi chạy được 'git'. Máy chủ đã cài git chưa?");

        // Chỉ nêu lệnh con (clone, init…), không in đối số: URL remote có thể mang thông tin không nên vào log.
        if (result.TimedOut)
            return (-1, $"git {args.FirstOrDefault()} quá {limit.TotalMinutes:0.#} phút, đã dừng.");

        return (result.ExitCode, result.ErrorOrOutput);
    }
}
