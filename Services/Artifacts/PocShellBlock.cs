namespace ICOGenerator.Services.Artifacts;

/// <summary>
/// Một khối của shell POC (CSS hoặc script của template) mà tool đọc/tìm file gập lại khi agent mở
/// <c>poc-demo.html</c> — xem <see cref="PocTemplate.ShellLineRanges"/>.
/// </summary>
/// <param name="StartLine">Dòng mở khối, đánh số từ 1.</param>
/// <param name="EndLine">Dòng đóng khối (tính cả dòng này).</param>
/// <param name="What">Nhãn ngắn hiện cho agent, vd "shell &lt;style&gt;".</param>
public sealed record PocShellBlock(int StartLine, int EndLine, string What)
{
    public bool Contains(int line) => line >= StartLine && line <= EndLine;
}
