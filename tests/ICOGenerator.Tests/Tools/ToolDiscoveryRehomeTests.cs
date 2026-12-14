using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Tools.Registry;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ICOGenerator.Tests.Tools;

// Bộ tool POC chuyển từ WorkspaceTools sang PocTools. ToolDefinitions khoá theo (ServiceType, MethodName),
// nên nếu đồng bộ chỉ "thêm cái chưa có" thì mỗi tool POC thành một dòng MỚI: bị tự cấp lại cho mọi vai
// (kể cả vai admin đã bỏ tick), còn dòng cũ — nơi gắn các AgentTool đang dùng — mồ côi vì ToolRegistry
// không còn tìm thấy method ở lớp cũ. Agent đang dựng POC mất hết tool POC sau lần khởi động đầu tiên.
public class ToolDiscoveryRehomeTests
{
    [Fact]
    public async Task Sync_MovesAPocToolRowToPocTools_KeepingItsIdGrantsAndActiveFlag()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options, new PassthroughApiKeyProtector());
        await db.Database.EnsureCreatedAsync();

        var pocId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        db.ToolDefinitions.Add(new ToolDefinition { Id = pocId, Name = "SetPocContent", ServiceType = "WorkspaceTools", MethodName = "SetPocContent", IsActive = false });
        db.ToolDefinitions.Add(new ToolDefinition { Id = fileId, Name = "WriteFile", ServiceType = "WorkspaceTools", MethodName = "WriteFile", IsActive = true });
        await db.SaveChangesAsync();

        var added = await new ToolDiscoveryService(db).SyncToolDefinitionsAsync();

        var poc = await db.ToolDefinitions.SingleAsync(x => x.MethodName == "SetPocContent");
        Assert.Equal(pocId, poc.Id);
        Assert.Equal("PocTools", poc.ServiceType);
        Assert.False(poc.IsActive);
        Assert.DoesNotContain("SetPocContent", added);

        var file = await db.ToolDefinitions.SingleAsync(x => x.MethodName == "WriteFile");
        Assert.Equal(fileId, file.Id);
        Assert.Equal("WorkspaceTools", file.ServiceType);
    }

    [Fact]
    public void Rehome_LeavesRowsWhoseMethodNoLongerExistsAnywhere()
    {
        var gone = new ToolDefinition { Name = "Gone", ServiceType = "WorkspaceTools", MethodName = "NoSuchTool" };

        ToolDiscoveryService.RehomeMovedTools([gone]);

        Assert.Equal("WorkspaceTools", gone.ServiceType);
    }

    [Fact]
    public void Rehome_DoesNotMoveARowOntoAMethodThatAlreadyHasOne()
    {
        var current = new ToolDefinition { Name = "SetPocContent", ServiceType = "PocTools", MethodName = "SetPocContent" };
        var stale = new ToolDefinition { Name = "SetPocContent", ServiceType = "WorkspaceTools", MethodName = "SetPocContent" };

        ToolDiscoveryService.RehomeMovedTools([current, stale]);

        Assert.Equal("WorkspaceTools", stale.ServiceType);
        Assert.Equal("PocTools", current.ServiceType);
    }
}
