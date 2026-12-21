using ICOGenerator.Services.Artifacts;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

public class WorkspaceFileFilterTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "icogen-ws");

    [Fact]
    public void IsInRegenerableDirectory_ReturnsFalse_ForFilesUnderRealSourceDirs()
    {
        Assert.False(IsRegenerable("README.md"));
        Assert.False(IsRegenerable(Path.Combine("src", "index.js")));
        Assert.False(IsRegenerable(Path.Combine("04_Implementation", "src", "frontend", "app.component.ts")));
    }

    [Theory]
    [InlineData("node_modules")]
    [InlineData("bin")]
    [InlineData("obj")]
    [InlineData(".git")]
    [InlineData(".vs")]
    public void IsInRegenerableDirectory_ReturnsTrue_ForEachRegenerableDirectory(string dir)
    {
        Assert.True(IsRegenerable(Path.Combine(dir, "anything.js")));
    }

    [Fact]
    public void IsInRegenerableDirectory_ReturnsTrue_ForNestedRegenerableDirectory()
    {
        // The real workspace shape that motivated the filter: a built Angular project's deps.
        Assert.True(IsRegenerable(Path.Combine("04_Implementation", "src", "frontend", "node_modules", "@angular", "core.js")));
    }

    [Fact]
    public void IsInRegenerableDirectory_IsCaseInsensitive()
    {
        Assert.True(IsRegenerable(Path.Combine("Node_Modules", "left-pad", "index.js")));
        Assert.True(IsRegenerable(Path.Combine("BIN", "app.dll")));
    }

    [Fact]
    public void IsInRegenerableDirectory_ReturnsFalse_WhenRegenerableNameIsTheFileItself()
    {
        // Only directory segments count; a file literally named "bin" or "obj" is a real artifact.
        Assert.False(IsRegenerable("bin"));
        Assert.False(IsRegenerable(Path.Combine("src", "obj")));
    }

    private static bool IsRegenerable(string relativePath) =>
        WorkspaceFileFilter.IsInRegenerableDirectory(Root, Path.Combine(Root, relativePath));

    // EnumerateFiles thay cho Directory.EnumerateFiles(AllDirectories) + lọc sau: kết quả phải GIỐNG HỆT
    // (cùng file, cùng thứ tự, cùng dạng đường dẫn) — khác ở chỗ không bước vào thư mục tái sinh được.
    [Fact]
    public void EnumerateFiles_MatchesFilteredFullWalk_AndSkipsRegenerableDirectories()
    {
        var root = Path.Combine(Path.GetTempPath(), "icogen-ws-enum-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var rel in new[]
                     {
                         "a.txt", ".env", Path.Combine("src", "app.ts"), Path.Combine("src", "obj"),
                         Path.Combine("src", "deep", "x.cs"), Path.Combine("node_modules", "left-pad", "index.js"),
                         Path.Combine("src", "bin", "app.dll"), Path.Combine("pkg", "node_modules", "y.js"),
                         Path.Combine(".git", "HEAD"), Path.Combine("docs", "readme.md")
                     })
            {
                var full = Path.Combine(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "x");
            }

            foreach (var pattern in new[] { "*", "*.*", "*.cs", "readme.md" })
            {
                var expected = Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
                    .Where(f => !WorkspaceFileFilter.IsInRegenerableDirectory(root, f))
                    .ToList();
                Assert.Equal(expected, WorkspaceFileFilter.EnumerateFiles(root, pattern).ToList());
            }

            var all = WorkspaceFileFilter.EnumerateFiles(root).Select(f => Path.GetRelativePath(root, f)).ToList();
            Assert.Contains(".env", all);
            Assert.Contains(Path.Combine("src", "obj"), all);
            Assert.DoesNotContain(all, f => f.Contains("node_modules") || f.StartsWith(".git") || f.Contains("bin"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best-effort */ }
        }
    }
}
