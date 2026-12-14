using ICOGenerator.Services.Poc;

namespace ICOGenerator.Tests.Artifacts;

/// <summary>
/// Nguồn vỏ POC THẬT (<c>Prompts/Design/poc-shell/</c>) cho test: ưu tiên bản copy trong bin, không có thì đi
/// ngược lên repo root — cùng cách tìm Prompts/ như PromptConventionTests.
/// </summary>
internal static class PocShellSource
{
    public static string Directory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Prompts", "Design", "poc-shell");
            if (PocShell.Exists(candidate))
                return candidate;
        }

        throw new DirectoryNotFoundException("Không tìm thấy Prompts/Design/poc-shell từ " + AppContext.BaseDirectory);
    }

    /// <summary>Vỏ POC đã ghép (một file HTML) — thứ PocDemoSeeder seed vào workspace.</summary>
    public static string Compose() => PocShell.Compose(Directory());
}
