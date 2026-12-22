using System.Security.Claims;
using ICOGenerator.Application.Poc;
using ICOGenerator.Application.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Chốt ghi vào hội thoại BA: chủ project trước, khoá nghiệm thu sau — đúng thứ tự RequirementsController
// từng tự kiểm, vì cửa ChatStream trả 403 cho ca thứ nhất và 409 cho ca thứ hai.
public class RequirementChatWriteGateTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Guid _openProject = Guid.NewGuid();
    private readonly Guid _acceptedProject = Guid.NewGuid();

    public RequirementChatWriteGateTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using var db = NewDb();
        db.Database.EnsureCreated();
        db.Projects.AddRange(
            new Project { Id = _openProject, Name = "Open", CreatedByUsername = "alice" },
            new Project { Id = _acceptedProject, Name = "Accepted", CreatedByUsername = "alice", PocAcceptedAtUtc = DateTime.UtcNow });
        db.SaveChanges();
    }

    [Fact]
    public async Task Owner_OfOpenProject_IsAllowed()
    {
        await using var db = NewDb();
        Assert.Equal(ChatWriteDenial.None, await NewGate(db, isOwner: true).CheckAsync(User(), _openProject));
    }

    [Fact]
    public async Task Owner_OfAcceptedProject_IsLocked()
    {
        await using var db = NewDb();
        Assert.Equal(ChatWriteDenial.Locked, await NewGate(db, isOwner: true).CheckAsync(User(), _acceptedProject));
    }

    [Fact]
    public async Task NotOwner_IsDeniedBeforeTheLock()
    {
        await using var db = NewDb();
        var gate = NewGate(db, isOwner: false);

        Assert.Equal(ChatWriteDenial.NotOwner, await gate.CheckAsync(User(), _openProject));
        // Không phải chủ VÀ đã khoá ⇒ vẫn báo NotOwner, như controller cũ kiểm chủ trước.
        Assert.Equal(ChatWriteDenial.NotOwner, await gate.CheckAsync(User(), _acceptedProject));
    }

    [Fact]
    public void Messages_AreTheOnesTheControllerUsedToSend()
    {
        Assert.Equal(PocAcceptanceGate.LockedMessage, RequirementChatWriteGate.MessageFor(ChatWriteDenial.Locked));
        Assert.False(string.IsNullOrWhiteSpace(RequirementChatWriteGate.MessageFor(ChatWriteDenial.NotOwner)));
        Assert.Equal(string.Empty, RequirementChatWriteGate.MessageFor(ChatWriteDenial.None));
    }

    private RequirementChatWriteGate NewGate(AppDbContext db, bool isOwner) =>
        new(new FixedOwnerGuard(isOwner), new PocAcceptanceGate(db));

    private static ClaimsPrincipal User() => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "alice") }, "test"));

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();

    private sealed class FixedOwnerGuard : IProjectAccessGuard
    {
        private readonly bool _isOwner;
        public FixedOwnerGuard(bool isOwner) => _isOwner = isOwner;

        public Task<bool> IsProjectOwnerAsync(ClaimsPrincipal user, Guid projectId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_isOwner);

        public Task<bool> CanAccessProjectAsync(ClaimsPrincipal user, Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> CanAccessDocumentAsync(ClaimsPrincipal user, Guid documentId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> CanAccessDocumentRevisionAsync(ClaimsPrincipal user, Guid revisionId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> CanAccessSourceFileAsync(ClaimsPrincipal user, Guid sourceFileId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> CanAccessCallLogAsync(ClaimsPrincipal user, Guid callLogId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
