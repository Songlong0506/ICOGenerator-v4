using System.Text.RegularExpressions;
using ICOGenerator.Services.Artifacts;

namespace ICOGenerator.Services.Builds;

/// <summary>Cách khởi động ứng dụng vừa sinh: lệnh trần + đối số, chạy trong bản sao của <paramref name="Folder"/>.</summary>
public sealed record AppLaunchPlan(string Executable, IReadOnlyList<string> Arguments, string Folder)
{
    private static readonly Regex NodeStart = new(@"^node\s+([\w./-]+\.(?:js|mjs|cjs))$", RegexOptions.Compiled);
    private static readonly Regex AssemblyName = new(@"<AssemblyName>\s*([^<\s]+)\s*</AssemblyName>", RegexOptions.Compiled);

    /// <summary>
    /// Dò ứng dụng web: csproj Web SDK đã có DLL trong <c>bin/Debug</c> (cổng biên dịch vừa build), không thì
    /// <c>package.json</c> có script <c>start</c> dạng <c>node &lt;file&gt;</c>. Null = không có gì để chạy thử.
    /// </summary>
    public static AppLaunchPlan? Find(string sourceRoot)
    {
        if (!Directory.Exists(sourceRoot))
            return null;

        foreach (var project in WorkspaceFileFilter.EnumerateFiles(sourceRoot, "*.csproj").OrderBy(f => f.Length))
        {
            var content = File.ReadAllText(project);
            if (!content.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))
                continue;

            var folder = Path.GetDirectoryName(project)!;
            var match = AssemblyName.Match(content);
            var assembly = (match.Success ? match.Groups[1].Value : Path.GetFileNameWithoutExtension(project)) + ".dll";
            var output = Path.Combine(folder, "bin", "Debug");
            var dll = Directory.Exists(output)
                ? Directory.EnumerateFiles(output, assembly, SearchOption.AllDirectories)
                    .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}"))
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
            if (dll != null)
                return new AppLaunchPlan("dotnet", [Path.GetRelativePath(folder, dll)], folder);
        }

        foreach (var package in WorkspaceFileFilter.EnumerateFiles(sourceRoot, "package.json").OrderBy(f => f.Length))
        {
            var start = NodeScripts.Get(File.ReadAllText(package), "start");
            var match = NodeStart.Match(start?.Trim() ?? string.Empty);
            if (match.Success)
                return new AppLaunchPlan("node", [match.Groups[1].Value], Path.GetDirectoryName(package)!);
        }

        return null;
    }
}
