using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Tools;
using Microsoft.Extensions.Configuration;
using Xunit;
using ICOGenerator.Services.Poc;

namespace ICOGenerator.Tests.Artifacts;

/// <summary>
/// Bản đồ POC cho vòng sửa: model đọc đúng khoảng dòng của màn/hàm cần sửa thay vì lật cả file. Thứ được giữ ở
/// đây: số dòng là số THẬT của file (ReadFile(offset = dòngĐầu - 1, limit) trả đúng khối đó), mỗi màn/modal/hàm
/// cấp cao đều có mặt, và ReadFile(limit) dừng đúng chỗ mà không gắn nhãn "truncated".
/// </summary>
public class PocOutlineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ico-pocoutline-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static string Html(string content, string script) => string.Join("\n",
        "<html><body>",
        PocTemplate.StartMarker,
        content,
        PocTemplate.EndMarker,
        PocTemplate.ScriptStartMarker,
        "<script>",
        script,
        "</script>",
        PocTemplate.ScriptEndMarker,
        "</body></html>");

    private const string Content = """
        <section class="page-view active" data-view="Work Order List">
          <h2>Work Order List</h2>
        </section>
        <section data-view="PM Order List" class="page-view">
          <h2>PM Order List</h2>
        </section>
        <div class="modal fade" id="assignModal" tabindex="-1">
          <div class="modal-dialog"></div>
        </div>
        """;

    private const string Script = """
        const workOrders = [
          { id: 'SC-1' }
        ];
        function renderWorkOrders() {
          return workOrders.map(x => x.id);
        }
        const approveCost = (id) => {
          return id;
        };
        """;

    [Fact]
    public void Build_ListsScreensModalsAndTopLevelDeclarations_WithRealLineNumbers()
    {
        var outline = PocOutline.Build(Html(Content, Script), "04_Implementation/poc-demo.html");

        // Dòng 1 = <html>, 2 = marker nội dung ⇒ section đầu ở dòng 3; mỗi khối kéo tới dòng trước khối kế.
        Assert.Contains("- screen \"Work Order List\": lines 3-5 (3 lines)", outline);
        Assert.Contains("- screen \"PM Order List\": lines 6-8", outline);        // data-view đứng trước class
        Assert.Contains("- modal #assignModal: lines 9-", outline);
        Assert.Contains("- data workOrders: lines", outline);
        Assert.Contains("- function renderWorkOrders: lines", outline);
        Assert.Contains("- function approveCost: lines", outline);
    }

    [Fact]
    public void Build_MissingRegions_SaysSoInsteadOfThrowing()
    {
        var outline = PocOutline.Build("<html></html>", "x.html");

        Assert.Contains("POC_CONTENT region not found.", outline);
        Assert.Contains("POC_SCRIPT region not found.", outline);
    }

    [Fact]
    public async Task ReadFile_WithLimit_ReturnsExactlyTheOutlinedBlock()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentWorkspace:RootPath"] = _root })
            .Build();
        var tools = new WorkspaceTools(config, new WorkspacePathResolver(config), null!, null!);
        tools.SetWorkspace("proj");
        var path = Path.Combine(tools.CurrentWorkspacePath, "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, string.Join("\n", Enumerable.Range(1, 10).Select(i => "line " + i)));

        var block = await tools.ReadFile("notes.txt", offset: 3, limit: 2);

        Assert.Equal("4: line 4\n5: line 5\n", block);
        Assert.DoesNotContain("truncated", block);
    }
}
