using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

/// <summary>
/// Bộ Chromium đóng gói sẵn trong <c>PlaywrightBrowsers/</c> phải khớp revision mà package
/// <c>Microsoft.Playwright</c> đòi. Lệch thì Playwright không nhận bộ đóng gói (nó tìm đúng thư mục
/// <c>chromium_headless_shell-&lt;revision&gt;</c>) → server offline lặng lẽ mất tầng kiểm POC (fail-open). Test
/// này bắt chuyện "nâng package mà quên thay bộ browser" lúc build thay vì lúc deploy.
/// </summary>
public class PlaywrightBrowserBundleTests
{
    [Fact]
    public void BundledRevisionMatchesPlaywrightPackage()
    {
        var browsersJson = Path.Combine(AppContext.BaseDirectory, ".playwright", "package", "browsers.json");
        var browsers = JsonNode.Parse(File.ReadAllText(browsersJson))!["browsers"]!.AsArray();
        var required = browsers.Single(b => (string?)b!["name"] == "chromium-headless-shell")!["revision"]!.GetValue<string>();

        Assert.Equal(required, BundleRevision());
    }

    [Fact]
    public void BundlePartsReassembleToRecordedHash()
    {
        var dir = Path.Combine(RepoRoot(), "PlaywrightBrowsers");
        var name = $"chromium_headless_shell-{BundleRevision()}-win64.zip";
        var parts = Directory.GetFiles(dir, name + ".0*").OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.NotEmpty(parts);

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in parts)
        {
            // Mỗi phần phải dưới trần 100MB/file của GitHub (giữ dưới mốc cảnh báo 50MB).
            Assert.True(new FileInfo(part).Length < 50L * 1024 * 1024, $"{Path.GetFileName(part)} vượt 50MB.");
            sha.AppendData(File.ReadAllBytes(part));
        }

        var expected = File.ReadAllText(Path.Combine(dir, name + ".sha256")).Trim();
        Assert.Equal(expected, Convert.ToHexString(sha.GetHashAndReset()), ignoreCase: true);
    }

    private static string BundleRevision()
    {
        var csproj = XDocument.Load(Path.Combine(RepoRoot(), "ICOGenerator.csproj"));
        return csproj.Descendants("PlaywrightBrowserBundleRevision").Single().Value.Trim();
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ICOGenerator.csproj")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("Không tìm thấy repo root từ " + AppContext.BaseDirectory);
    }
}
