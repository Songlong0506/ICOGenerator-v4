using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Localization;
using ICOGenerator.Services.Requirements.Ux;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Requirements;

/// <summary>
/// BƯỚC DUYỆT DANH SÁCH MÀN trước khi dựng POC: người dùng đổi DẠNG của một màn (danh sách → kanban, form → nhập
/// theo bước…) ngay trên thẻ màn ở tab "Trực quan" của bản Brief đang chờ duyệt. Duyệt Brief là lúc app bắt đầu
/// sinh AI Design Spec rồi dựng POC từ bản thiết kế UX — nên đây là chỗ cuối cùng người dùng nhìn thấy cả danh
/// sách màn và dạng được chọn, trước khi mọi thứ được dựng theo nó.
///
/// <para>
/// Cùng khuôn với <see cref="ConfirmDataModelUseCase"/>: CHỈ lưu — không gọi LLM, không ghi lượt hội thoại, không
/// soạn lại Brief (chữ Brief không nêu dạng màn, nên bản đang chờ duyệt vẫn đúng nguyên văn). Ghi vào HAI chỗ:
/// </para>
/// <list type="bullet">
///   <item><c>Project.UxBlueprint</c> — bản sống mà bước sinh AI Design Spec và POC đọc khi bấm duyệt; kèm
///   <see cref="UxBlueprint.PatternChoices"/> để mọi lần thiết kế lại sau còn giữ lựa chọn
///   (<see cref="UxScreenPatterns.ApplyChoices"/>).</item>
///   <item>Ảnh chụp <c>ProjectDocument.UxBlueprintSnapshot</c> của bản Brief nháp — thứ tab "Trực quan" vẽ, để thẻ
///   màn hiện đúng dạng vừa chọn và bản V{n} mở lại sau này vẫn khớp cái người dùng đã duyệt.</item>
/// </list>
///
/// <para><b>Server không tin lựa chọn client gửi:</b> chỉ nhận dạng nằm trong <see cref="UxScreenPatterns.Options"/>
/// của chính màn đó trên bản sống, rồi chấm lại bằng <see cref="UxBlueprintLint"/> — lựa chọn làm phát sinh lỗi
/// thiết kế mới thì KHÔNG lưu gì và trả đúng câu lỗi.</para>
/// </summary>
public class ChangeScreenPatternUseCase
{
    private readonly AppDbContext _db;

    public ChangeScreenPatternUseCase(AppDbContext db) => _db = db;

    /// <summary><paramref name="Pattern"/> = dạng màn sau khi đổi (rỗng ⇒ không lưu gì, xem <paramref name="Error"/>).</summary>
    public sealed record Result(string Pattern, string Error = "");

    public async Task<Result> ExecuteAsync(Guid projectId, Guid documentId, string? screenId, string? pattern, CancellationToken cancellationToken = default)
    {
        var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        var doc = await _db.ProjectDocuments.FirstOrDefaultAsync(d => d.Id == documentId && d.ProjectId == projectId, cancellationToken);
        if (project == null || doc == null)
            return new Result("", Loc.T("ChangeScreenPatternUseCase.Stale"));
        if (doc.VersionName != ProjectDocument.DraftVersion)
            return new Result("", Loc.T("ChangeScreenPatternUseCase.Approved"));

        var live = UxBlueprintBuilder.Parse(project.UxBlueprint);
        var snapshot = UxBlueprintBuilder.Parse(doc.UxBlueprintSnapshot);
        var result = Apply(live, snapshot, screenId, pattern, project.FlowMap, DateTime.UtcNow);
        if (result.Error.Length > 0)
            return result;

        project.UxBlueprint = UxBlueprintBuilder.Serialize(live);
        doc.UxBlueprintSnapshot = UxBlueprintBuilder.Serialize(snapshot);
        await _db.SaveChangesAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// Đổi dạng màn <paramref name="screenId"/> (ID màn trong ảnh chụp của bản Brief) trên cả bản sống
    /// <paramref name="live"/> lẫn ảnh chụp <paramref name="snapshot"/> — tách khỏi DB để test như hàm thuần.
    /// Lỗi ⇒ không bản nào bị đụng tới.
    /// </summary>
    public static Result Apply(UxBlueprint live, UxBlueprint snapshot, string? screenId, string? pattern, string? flowMapJson, DateTime now)
    {
        var wanted = (pattern ?? string.Empty).Trim().ToLowerInvariant();
        if (!UxPattern.All.Contains(wanted))
            return new Result("", Loc.T("ChangeScreenPatternUseCase.Invalid"));

        // Màn được chọn trên thẻ là màn của ẢNH CHỤP; trên bản sống tìm theo ID rồi theo tên. Không thấy ở một
        // trong hai ⇒ bản thiết kế đã đổi kể từ khi soạn bản Brief này (người dùng chat thêm rồi bấm lại "Write
        // Requirement") — đổi theo thẻ cũ là đổi nhầm màn.
        var shown = UxScreenPatterns.Find(snapshot, screenId, null);
        var screen = shown == null ? null : UxScreenPatterns.Find(live, shown.Id, shown.Name);
        if (shown == null || screen == null)
            return new Result("", Loc.T("ChangeScreenPatternUseCase.Stale"));

        if (UxBlueprintBuilder.NormalizePattern(screen.Pattern) == wanted && UxBlueprintBuilder.NormalizePattern(shown.Pattern) == wanted)
            return new Result(wanted);

        if (!UxScreenPatterns.Allows(live, screen, wanted))
            return new Result("", Loc.T("ChangeScreenPatternUseCase.NotAllowed", screen.Name));

        // Chấm lại cả bản thiết kế với dạng mới: lỗi nào CHƯA có trước đó là lỗi do lựa chọn này gây ra.
        var before = UxBlueprintLint.Errors(UxBlueprintLint.Check(live, flowMapJson)).Select(f => f.Message).ToHashSet();
        var previous = screen.Pattern;
        screen.Pattern = wanted;
        var introduced = UxBlueprintLint.Errors(UxBlueprintLint.Check(live, flowMapJson))
            .FirstOrDefault(f => !before.Contains(f.Message));
        screen.Pattern = previous;
        if (introduced != null)
            return new Result("", Loc.T("ChangeScreenPatternUseCase.Lint", introduced.Message));

        UxScreenPatterns.Choose(live, screen, wanted, now);
        live.Journeys = UxJourneyAnalyzer.Journeys(live, flowMapJson);
        live.Findings = UxBlueprintLint.Check(live, flowMapJson);
        live.Metrics = UxJourneyAnalyzer.Metrics(live, flowMapJson);

        UxScreenPatterns.Choose(snapshot, shown, wanted, now);
        return new Result(wanted);
    }
}
