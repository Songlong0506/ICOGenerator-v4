using ICOGenerator.Localization;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements.Templates;
using System.Runtime.ExceptionServices;
using ICOGenerator.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Sources;
using ICOGenerator.Services.Requirements.Spec;
using ICOGenerator.Services.Requirements.Ux;
using ICOGenerator.Services.Llm.CallLogs;

namespace ICOGenerator.Services.Requirements.Documents;

/// <summary>
/// Các tài liệu sinh SAU khi requirement đã được duyệt: AI Design Spec (bước Approve) và bộ tài liệu kỹ
/// thuật BRD/SRS/FSD/UserStories (bước 2 của Delivery Pipeline). Cả hai ghi thẳng vào phiên bản V{n} đã
/// duyệt — không qua cổng readiness/draft như luồng phía user (xem <see cref="ProductBriefDraftService"/>).
/// </summary>
public class RequirementDocsService
{
    private readonly AppDbContext _db;
    private readonly ILlmClient _llm;
    private readonly RequirementTemplateService _templateService;
    private readonly RequirementPromptBuilder _promptBuilder;
    private readonly RequirementResponseParser _responseParser;
    private readonly RequirementDocumentGenerator _documentGenerator;
    private readonly PromptTemplateService _promptTemplateService;
    private readonly IProjectArtifactCatalog _artifactCatalog;
    private readonly OrganizationContextService _orgContext;
    private readonly BAAgentResolver _agentResolver;

    // Mỗi lượt viết nhóm màn của spec chạy trong một DI scope riêng (DbContext riêng cho call log/ngân sách) để
    // các lượt song song không dùng chung một DbContext. Null (test dựng tay) ⇒ các nhóm chạy tuần tự trên _llm.
    private readonly IServiceScopeFactory? _scopeFactory;

    public RequirementDocsService(
        AppDbContext db,
        ILlmClient llm,
        RequirementTemplateService templateService,
        RequirementPromptBuilder promptBuilder,
        RequirementResponseParser responseParser,
        RequirementDocumentGenerator documentGenerator,
        PromptTemplateService promptTemplateService,
        IProjectArtifactCatalog artifactCatalog,
        OrganizationContextService orgContext,
        BAAgentResolver agentResolver,
        IServiceScopeFactory? scopeFactory = null)
    {
        _db = db;
        _llm = llm;
        _templateService = templateService;
        _promptBuilder = promptBuilder;
        _responseParser = responseParser;
        _documentGenerator = documentGenerator;
        _promptTemplateService = promptTemplateService;
        _artifactCatalog = artifactCatalog;
        _orgContext = orgContext;
        _agentResolver = agentResolver;
        _scopeFactory = scopeFactory;
    }

    /// <summary>
    /// Bước Approve (chạy đồng bộ): sinh AI Design Spec từ Product Brief ĐÃ DUYỆT của một phiên bản
    /// requirement (V{n}), ghi thẳng vào phiên bản đó (đã duyệt) và trả về nội dung spec để khởi động
    /// delivery workflow dựng POC. Tách khỏi "Write Requirement" để không sinh lại spec mỗi lần user
    /// chỉnh Product Brief — chỉ sinh một lần khi đã chốt requirement.
    /// </summary>
    /// <param name="onProgress">Callback (kind, message, detail) báo tiến độ live cho UI; null khi gọi đồng bộ.</param>
    /// <param name="onToken">Callback nhận từng token khi model soạn spec, để stream "đang gõ" lên UI.</param>
    /// <param name="workflowRunId">Run liên quan để gắn chi phí token vào đúng workflow run (null nếu gọi ngoài workflow).</param>
    public async Task<string> GenerateAiDesignSpecAsync(Guid projectId, string versionName, Action<string, string, string?>? onProgress = null, Action<string>? onToken = null, Guid? workflowRunId = null, CancellationToken cancellationToken = default)
    {
        void Report(string kind, string message, string? detail = null) => onProgress?.Invoke(kind, message, detail);

        Report("setup", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync"));

        var project = await _db.Projects
            .Include(x => x.Documents)
            .FirstOrDefaultAsync(x => x.Id == projectId, cancellationToken)
            ?? throw new InvalidOperationException($"Project not found: {projectId}.");

        var ba = await _agentResolver.GetRequiredAsync(cancellationToken);
        var model = ba.AiModel!;

        var productBrief = ProjectDocumentLookup.GetContent(project, _artifactCatalog.ProductBrief.FileName, versionName);
        if (string.IsNullOrWhiteSpace(productBrief))
            throw new InvalidOperationException(Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.2", versionName));

        // Spec là đầu vào duy nhất của bước dựng POC — đưa bối cảnh tổ chức (phòng ban/chức danh thật)
        // vào đây để dữ liệu mẫu của POC mang tên thật của đơn vị yêu cầu. Bản cho bước soạn tài liệu: chỉ sự
        // thật của nền tảng, không có luật phỏng vấn (xem BuildDocumentContextAsync). Fail-open: không có dữ
        // liệu HR thì chỉ còn khối nền tảng.
        var organizationContext = await _orgContext.BuildDocumentContextAsync(project.OrgUnitCode, cancellationToken);

        // Dữ liệu mẫu THẬT từ file người dùng đính kèm (Excel/CSV/Word) — để POC dựng từ spec demo bằng
        // đúng danh mục của họ. Chỉ đọc, fail-open: không có file nào thì khối này rỗng và prompt như cũ.
        // Cùng hàm mà AuditPocContent dùng làm chuẩn đối chiếu (hai đầu phải đọc cùng một nguồn, nếu không cổng
        // kiểm sẽ chấm POC theo một tập dữ liệu khác với tập đã đưa vào prompt).
        var realSampleData = await RealSampleDataReader.ReadAsync(_db, projectId, cancellationToken);

        // Chỗ bản thiết kế UX và bảng phân quyền nói ngược nhau (nút không ai được bấm, vai có menu mà không có
        // quyền) — đưa vào prompt cùng luật phân xử cố định, và báo ra tiến độ để người dùng thấy.
        var permissionConflicts = SpecPermissionConflicts.Find(project.UxBlueprint, project.PermissionMatrix);
        var permissionConflictBlock = permissionConflicts.Count > 0 ? string.Join("\n", permissionConflicts) : null;
        if (permissionConflictBlock != null)
            Report("observation", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.18", permissionConflicts.Count), permissionConflictBlock);

        // Bản thiết kế cho cả lần sinh này: hành trình tính lại từ bảng luồng MỘT lần, dùng chung cho khối prompt
        // (model viết §6 theo nó) và cho §6d chèn cuối bước — hai chỗ tính riêng là hai hành trình khác nhau.
        var blueprint = UxSpecSections.ForSpec(project.UxBlueprint, project.FlowMap);

        var prompt = _promptBuilder.BuildAiDesignSpec(
            project,
            productBrief,
            ProjectDocumentLookup.GetContent(project, _artifactCatalog.AiDesignSpec.FileName, versionName),
            organizationContext ?? string.Empty,
            realSampleData,
            // Bảng phân quyền người dùng đã chốt từng ô. Không có khối này thì phân quyền chỉ tồn tại dưới
            // dạng văn xuôi trong Product Brief, và POC dựng ra một bộ màn hình không phân biệt vai — thứ
            // mà người xem demo không có cách nào nghiệm thu. Fail-open: chưa chốt ⇒ khối rỗng, prompt như cũ.
            PermissionMatrixBuilder.RenderConfirmedBlock(project.PermissionMatrix),
            // Bảng luồng BA ráp ở bước "Write Requirement" — cùng bảng mà mục "Luồng sử dụng điển hình" của
            // Product Brief kể lại, nên nó là thứ người dùng đã duyệt cùng bản Brief. Nó vá đúng một mục mà
            // spec vốn phải TỰ NGHĨ RA: luồng → chuyển trạng thái ở "## 8. Business Rules". Mô hình dữ liệu thì
            // spec KHÔNG có — đó là việc của bước đề xuất kiến trúc sau khi POC được duyệt, xem
            // ai-design-spec.v1.md. Chưa có bảng ⇒ khối rỗng, prompt như cũ.
            FlowMapBuilder.RenderBlock(project.FlowMap),
            // Bản thiết kế UX: màn hình theo pattern, hành động + vị trí, hành trình (điều hướng theo vai thì
            // không — §5 do UxSpecSections chèn tất định sau lượt này).
            UxBlueprintRenderer.RenderSpecBlock(blueprint),
            // Bảng báo cáo — các màn hình báo cáo đã có tên trong phạm vi, nhưng chỉ khối này chở được
            // chúng lấy số từ đâu và gộp/lọc theo chiều nào.
            ReportMapBuilder.RenderConfirmedBlock(project.ReportMap),
            // Cách đặc tả riêng của các dạng màn CÓ trong bản thiết kế — không có bản thiết kế ⇒ rỗng.
            SpecPatternGuide.Select(_promptTemplateService.Get(SpecPatternGuide.TemplatePath), project.UxBlueprint),
            permissionConflictBlock);

        // Có bản thiết kế UX ⇒ sinh spec theo NHIỀU lượt: một lượt KHUNG (mọi mục trừ thân từng màn của §6) rồi
        // các lượt viết nhóm màn chạy song song (xem SpecScreenAssembler). Gateway đệm cả câu trả lời và cắt kết
        // nối ở ~8 phút, mà thời gian nằm ở OUTPUT — một lượt viết cả spec 10–15 màn chạm ngưỡng đó. Không có
        // bản thiết kế thì không có danh sách màn để chia ⇒ một lượt như trước.
        var designedScreens = blueprint.Screens
            .Select(s => s.Name.Trim())
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var split = designedScreens.Count > 0;

        var systemPrompt = _promptTemplateService.Get("BusinessAnalyst/ai-design-spec.v1.md");
        // Lời dặn của lượt khung nối vào CUỐI prompt: system + prompt dữ liệu giữ nguyên làm tiền tố chung của
        // mọi lượt (khung, nhóm màn, hỏi lại, vòng sửa) để đọc từ cache.
        var firstPrompt = split ? prompt + "\n\n" + SpecSkeletonInstruction : prompt;
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, systemPrompt),
            new(ChatRole.User, firstPrompt)
        };

        Report("tool", Loc.T(split ? "RequirementDocsService.GenerateAiDesignSpecAsync.19" : "RequirementDocsService.GenerateAiDesignSpecAsync.3"));

        var (callResult, structuredSpec) = await _llm.ChatStructuredAsync<BAAiDesignSpecResult>(
            model, messages, new ModelCallLogContext(projectId, ba, "BAAiDesignSpec", workflowRunId), onToken, cancellationToken);

        // On a failed call, do NOT fall through to a fabricated spec: surface the failure so the caller can
        // report it and the user retries, rather than silently feeding an empty spec into the POC step.
        if (!callResult.IsSuccess)
        {
            var detail = callResult.ErrorMessage ?? callResult.Content;
            Report("error", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.4"), detail);
            throw new InvalidOperationException($"LLM call failed: {detail}");
        }

        Report("observation", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.5"));

        var result = _responseParser.ReadAiDesignSpec(structuredSpec, callResult.Content);

        // Lời gọi "thành công" mà không lấy ra được nội dung spec (JSON sai hình dạng, bọc sai, văn xuôi):
        // hỏi lại MỘT lần. Lưới đòi lại chung của LlmClient cố ý bỏ qua ca "có JSON nhưng sai hình dạng" vì
        // nhiều caller có parser tay đỡ được; spec thì không có parser tay nào đỡ nữa (xem TryParseAiDesignSpec),
        // nên việc hỏi lại thuộc về đây. Lượt hỏi lại giữ nguyên system + tiền tố prompt (đọc từ cache), chỉ
        // nối một lời nhắc định dạng vào cuối, và không stream: chữ của nó nối vào bản nháp hỏng chỉ ra rác.
        if (result == null)
        {
            Report("observation", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.16"), ResponseHead(callResult.Content));

            var retryMessages = new List<ChatMessage>
            {
                messages[0],
                new(ChatRole.User, firstPrompt + "\n\n" + SpecFormatReminder)
            };
            var (retryCall, retryStructured) = await _llm.ChatStructuredAsync<BAAiDesignSpecResult>(
                model, retryMessages, new ModelCallLogContext(projectId, ba, "BAAiDesignSpecRetry", workflowRunId), onToken: null, cancellationToken);

            if (retryCall.IsSuccess)
                result = _responseParser.ReadAiDesignSpec(retryStructured, retryCall.Content);
        }

        // Vẫn không đọc được: dừng và báo, KHÔNG dựng spec thay. Spec là đầu vào duy nhất của bước dựng POC;
        // một bản chép lại Product Brief đi qua đây sẽ được duyệt và dựng POC mà không ai biết (ca JD Library
        // V2/V3). Người dùng chạy lại bước này là đủ — Product Brief đã duyệt vẫn nguyên.
        if (result == null)
        {
            Report("error", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.17"), ResponseHead(callResult.Content));
            throw new InvalidOperationException(
                "AI Design Spec response could not be read (no spec content after one retry). Response head: "
                + ResponseHead(callResult.Content));
        }

        if (split)
        {
            // §8 do lượt KHUNG viết ⇒ đối chiếu quy tắc với Brief và sửa ngay trên bản khung, TRƯỚC các lượt nhóm
            // màn: BR mà vòng sửa thêm vào có số để các màn dẫn chiếu, và prompt vòng sửa không phải chở cả §6 (ca
            // CMMS: 38k ký tự). Tầng màn hình của Brief không so (screens: false): Brief kể đúng các màn của bản thiết
            // kế, và §6 do code ghép đúng tên bản thiết kế — màn thiếu được viết bù ngay dưới đây.
            result.AiDesignSpec.Content = await FixParityAsync(
                spec => SpecBriefParityChecker.Check(productBrief, spec, screens: false),
                result.AiDesignSpec.Content, systemPrompt, prompt, projectId, ba, model, Report, workflowRunId, cancellationToken);

            // Viết thân từng màn theo nhóm (song song). Nhóm nào hỏng sau một lần thử lại thì cả bước lỗi — không
            // ghép một §6 mất cả một nhóm.
            var skeleton = result.AiDesignSpec.Content;
            var plan = SpecScreenAssembler.PlanBatches(designedScreens);
            Report("tool", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.20", designedScreens.Count, plan.Count));
            var written = await GenerateScreenBodiesAsync(
                projectId, ba, model, systemPrompt, prompt, skeleton, designedScreens, ScreensPurpose, Report, workflowRunId, cancellationToken);

            // Màn mà nhóm của nó bỏ sót ⇒ viết bù RIÊNG các màn đó bằng chính lượt nhóm màn (cùng tiền tố, đọc từ
            // cache), rồi ghép theo đúng thứ tự bản thiết kế. Không đẩy chúng sang vòng sửa parity: lời gọi đó chở cả
            // spec, và màn bù bị nối CUỐI §6 với số kế tiếp — lệch thứ tự menu. Viết bù hỏng ⇒ fail-open, đi tiếp với
            // các màn đã có (như vòng sửa parity trước đây).
            var missing = designedScreens.Where(n => !written.Bodies.ContainsKey(n)).ToList();
            if (missing.Count > 0)
            {
                Report("tool", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.25", missing.Count), string.Join(", ", missing));
                try
                {
                    var refill = await GenerateScreenBodiesAsync(
                        projectId, ba, model, systemPrompt, prompt, skeleton, missing, ScreensRefillPurpose, Report, workflowRunId, cancellationToken);
                    foreach (var (name, body) in refill.Bodies)
                        written.Bodies[name] = body;
                    written.Assumptions.AddRange(refill.Assumptions);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Đã báo lỗi của nhóm ở tiến độ; chốt đối chiếu bản thiết kế bên dưới nói phần còn thiếu.
                }
            }

            result.AiDesignSpec.Content = SpecScreenAssembler.Assemble(
                skeleton,
                designedScreens.Where(written.Bodies.ContainsKey).Select(n => (n, written.Bodies[n])).ToList());

            // Chốt cuối trên §6 đã ghép, đọc bằng đúng parser của audit POC (PocSpec): màn của bản thiết kế còn thiếu
            // sau lượt viết bù thì báo ra tiến độ — fail-open, không chặn pipeline.
            var blueprintGap = SpecBriefParityChecker.CheckBlueprint(project.UxBlueprint, result.AiDesignSpec.Content);
            if (blueprintGap != null)
                Report("observation", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.26"), blueprintGap);

            // Giả định cấp field mà các lượt nhóm màn tự đưa vào §10 — bản khung viết §10 trước khi có chi tiết màn.
            result.AiDesignSpec.Content = SpecScreenAssembler.AppendAssumptions(result.AiDesignSpec.Content, written.Assumptions);
        }
        else
        {
            // Không có bản thiết kế ⇒ một lượt viết cả spec; đối chiếu cả màn hình lẫn quy tắc với Brief.
            result.AiDesignSpec.Content = await FixParityAsync(
                spec => SpecBriefParityChecker.Check(productBrief, spec),
                result.AiDesignSpec.Content, systemPrompt, prompt, projectId, ba, model, Report, workflowRunId, cancellationToken);
        }

        // §6b dựng TẤT ĐỊNH từ bảng phân quyền đã chốt (chưa chốt ⇒ "- Không có"), thay mọi §6b model/vòng sửa
        // lỡ viết. Chạy TRƯỚC UxSpecSections để thứ tự mục là 6, 6b, 6c, 6d, 6e, 7. Xem PermissionSpecSection.
        result.AiDesignSpec.Content = PermissionSpecSection.Apply(result.AiDesignSpec.Content, project.PermissionMatrix);

        // Chèn TẤT ĐỊNH bản thiết kế UX: §5 điều hướng theo vai, §6c từng hành động + vị trí (audit POC đọc
        // mục này), §6d hành trình (kịch bản nghiệm thu đi theo), §6e bảng trường dữ liệu (form của POC và bảng của
        // bước Architecture theo) — cùng bản thiết kế đã đưa vào prompt.
        result.AiDesignSpec.Content = UxSpecSections.Apply(result.AiDesignSpec.Content, blueprint);

        Report("tool", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.14"));

        await _documentGenerator.GenerateAiDesignSpecVersionFile(project, ba.Id, versionName, result,
            blueprint.Screens.Count > 0 ? UxBlueprintBuilder.Serialize(blueprint) : null);
        await _db.SaveChangesAsync(cancellationToken);

        Report("final", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.15", versionName));
        return result.AiDesignSpec.Content;
    }

    /// <summary>
    /// Đối chiếu tất định <paramref name="spec"/> với Product Brief (qua <paramref name="check"/>); lệch thì cho BA
    /// sửa ĐÚNG MỘT vòng, kèm báo cáo lệch — spec là đầu vào duy nhất của POC, thiếu ở đây là POC thiếu luôn mà audit
    /// POC (chỉ so với spec) không thấy. Fail-open: vòng sửa lỗi/vẫn lệch thì trả bản tốt nhất đang có.
    /// </summary>
    private async Task<string> FixParityAsync(
        Func<string, string?> check, string spec, string systemPrompt, string prompt, Guid projectId, Agent ba, AiModel model,
        Action<string, string, string?> report, Guid? workflowRunId, CancellationToken cancellationToken)
    {
        var parityReport = check(spec);
        if (parityReport == null)
            return spec;

        report("tool", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.6"), parityReport);

        // Vòng sửa chỉ xin PHẦN CẦN THÊM rồi app ghép vào đúng mục (SpecSectionPatcher) — không bắt model xuất lại
        // toàn bộ spec. Xuất lại cả spec là output dài nhất tuyến (ca CMMS: 74k token, 5,7 phút) cho vài màn/quy tắc
        // bị thiếu, đủ dài để gateway cắt giữa chừng, và mỗi lần viết lại là một cơ hội đổi hỏng phần vốn đã đúng.
        var fixPrompt = prompt
            + "\n\n## BẢN AI DESIGN SPEC VỪA SINH (chưa đạt — cần bổ sung)\n"
            + spec
            + "\n\n## KẾT QUẢ ĐỐI CHIẾU TỰ ĐỘNG VỚI PRODUCT BRIEF\n"
            + parityReport
            + "\n\n" + SpecPatchInstruction;

        var fixMessages = new List<ChatMessage>
        {
            new(ChatRole.System, systemPrompt),
            new(ChatRole.User, fixPrompt)
        };

        var (fixCall, fixPatch) = await _llm.ChatStructuredAsync<BAAiDesignSpecPatch>(
            model, fixMessages, new ModelCallLogContext(projectId, ba, "BAAiDesignSpecParityFix", workflowRunId), onToken: null, cancellationToken);

        if (!fixCall.IsSuccess)
        {
            report("observation", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.13"), fixCall.ErrorMessage ?? fixCall.Content);
            return spec;
        }

        var patch = fixPatch ?? LlmJson.TryDeserialize<BAAiDesignSpecPatch>(fixCall.Content ?? string.Empty);
        var patched = SpecSectionPatcher.Apply(spec, patch?.Additions);
        if (patched.Applied == 0)
        {
            // Không ghép được phần nào (JSON hỏng, sai mục) ⇒ giữ bản vòng đầu.
            report("observation", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.12"), ResponseHead(fixCall.Content));
            return spec;
        }

        var remaining = check(patched.Spec);
        report("observation", remaining == null
            ? Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.10")
            : Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.11"), remaining);
        return patched.Spec;
    }

    // Purpose của lượt viết nhóm màn, lượt viết bù màn bị bỏ sót, và lượt thử lại của chúng (purpose + "Retry").
    // Cùng tiền tố BAAiDesignSpec để báo cáo chi phí/thời gian (journey.py, Usage) gom chung vào bước spec.
    internal const string ScreensPurpose = "BAAiDesignSpecScreens";
    internal const string ScreensRefillPurpose = "BAAiDesignSpecScreensRefill";

    // Kết quả viết thân màn: tên màn đúng như bản thiết kế → thân khối, cộng các giả định mà các lượt tự đưa.
    private sealed record ScreenBodies(Dictionary<string, string> Bodies, List<string> Assumptions);

    /// <summary>
    /// Viết thân của mọi màn trong <paramref name="screens"/> theo nhóm (<see cref="SpecScreenAssembler.PlanBatches"/>),
    /// các nhóm chạy SONG SONG khi có scope factory (mỗi nhóm một DI scope ⇒ DbContext riêng cho call log), tuần
    /// tự khi không có. Mỗi nhóm được thử lại đúng MỘT lần; vẫn hỏng ⇒ huỷ các nhóm còn lại và ném.
    /// </summary>
    /// <returns>Màn mà lượt của nó không viết thì vắng mặt trong <c>Bodies</c> — caller viết bù.</returns>
    private async Task<ScreenBodies> GenerateScreenBodiesAsync(
        Guid projectId, Agent ba, AiModel model, string systemPrompt, string prompt, string skeleton,
        IReadOnlyList<string> screens, string purpose, Action<string, string, string?> report, Guid? workflowRunId,
        CancellationToken cancellationToken)
    {
        var batches = SpecScreenAssembler.PlanBatches(screens);

        // Tiền tố chung của mọi nhóm: system + prompt dữ liệu + bản khung (gồm §8 Business Rules — các màn dẫn
        // chiếu đúng số BR-n, tên trạng thái/field/vai của khung). Chỉ đoạn dặn cuối cùng khác nhau giữa các nhóm.
        var sharedPrefix = prompt + SkeletonForScreensHeader + skeleton.Trim();

        Task<ScreenBodies> Run(int index, CancellationToken token) =>
            GenerateScreenBatchAsync(projectId, ba, model, systemPrompt, sharedPrefix, batches[index], index, batches.Count, purpose, report, workflowRunId, token);

        var found = new ScreenBodies(new Dictionary<string, string>(StringComparer.Ordinal), new List<string>());
        void Merge(ScreenBodies part)
        {
            foreach (var (name, body) in part.Bodies)
                found.Bodies[name] = body;
            found.Assumptions.AddRange(part.Assumptions);
        }

        if (_scopeFactory == null)
        {
            for (var i = 0; i < batches.Count; i++)
                Merge(await Run(i, cancellationToken));
            return found;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = Enumerable.Range(0, batches.Count).Select(async i =>
        {
            try
            {
                return await Run(i, cts.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Một nhóm hỏng hẳn ⇒ bước đằng nào cũng lỗi: huỷ các nhóm còn đang chạy, khỏi đốt token vô ích.
                cts.Cancel();
                throw;
            }
        }).ToList();

        try
        {
            await Task.WhenAll(tasks);
        }
        catch when (!cancellationToken.IsCancellationRequested)
        {
            // WhenAll ném lỗi của task ĐẦU TIÊN theo thứ tự — có thể chỉ là OperationCanceled của nhóm bị huỷ
            // theo. Ném lại lỗi thật của nhóm đã hỏng.
            var failure = tasks.Where(t => t.IsFaulted)
                .Select(t => t.Exception!.InnerException)
                .FirstOrDefault(e => e is not null and not OperationCanceledException);
            if (failure != null)
                ExceptionDispatchInfo.Throw(failure);
            throw;
        }

        foreach (var task in tasks)
            Merge(task.Result);
        return found;
    }

    // Một nhóm màn: gọi, đọc các khối; hỏng (lỗi gọi hoặc không đọc ra khối nào) ⇒ thử lại đúng một lần.
    private async Task<ScreenBodies> GenerateScreenBatchAsync(
        Guid projectId, Agent ba, AiModel model, string systemPrompt, string sharedPrefix, IReadOnlyList<string> batch,
        int index, int total, string purpose, Action<string, string, string?> report, Guid? workflowRunId, CancellationToken cancellationToken)
    {
        var names = string.Join(", ", batch);
        var userPrompt = sharedPrefix + "\n\n" + ScreensInstruction(batch);
        report("tool", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.21", index + 1, total), names);

        string? lastFailure = null;
        var lastFailureWasUnreadable = false;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var retry = attempt > 1;
            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                // Lượt thử lại sau một câu trả lời không đọc được thì nối lời nhắc định dạng; sau lỗi gọi (gateway
                // cắt) thì gửi lại y nguyên.
                new(ChatRole.User, retry && lastFailureWasUnreadable
                    ? userPrompt + "\n\n" + ScreensFormatReminder
                    : userPrompt)
            };

            var (call, value) = await CallInOwnScopeAsync<BAAiDesignSpecScreensResult>(
                model, messages, new ModelCallLogContext(projectId, ba, retry ? purpose + "Retry" : purpose, workflowRunId), cancellationToken);

            if (call.IsSuccess)
            {
                var (markdown, assumptions) = ReadScreens(value, call.Content);
                var blocks = SpecScreenAssembler.ParseScreenBlocks(markdown, batch);
                if (blocks.Count > 0)
                {
                    var missing = batch.Where(n => !blocks.ContainsKey(n)).ToList();
                    report("observation", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.22", index + 1, total, blocks.Count, batch.Count),
                        missing.Count > 0 ? string.Join(", ", missing) : null);
                    return new ScreenBodies(blocks, assumptions);
                }
                lastFailure = ResponseHead(call.Content);
                lastFailureWasUnreadable = true;
            }
            else
            {
                lastFailure = call.ErrorMessage ?? call.Content ?? "LLM call failed";
                lastFailureWasUnreadable = false;
            }

            if (!retry)
                report("observation", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.23", index + 1, total), lastFailure);
        }

        report("error", Loc.T("RequirementDocsService.GenerateAiDesignSpecAsync.24", index + 1, total), lastFailure);
        throw new InvalidOperationException(
            $"AI Design Spec screen batch {index + 1}/{total} ({names}) failed after one retry: {lastFailure}");
    }

    // Lời gọi của một nhóm màn trên ILlmClient của scope riêng (xem _scopeFactory). Lỗi ném ra từ client (ngoài
    // huỷ) quy về một lời gọi hỏng để nhóm được thử lại như mọi lỗi gọi khác.
    private async Task<(LlmCallResult Result, T? Value)> CallInOwnScopeAsync<T>(
        AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, CancellationToken cancellationToken) where T : class
    {
        try
        {
            if (_scopeFactory == null)
                return await _llm.ChatStructuredAsync<T>(model, messages, logContext, onToken: null, cancellationToken);

            await using var scope = _scopeFactory.CreateAsyncScope();
            var llm = scope.ServiceProvider.GetRequiredService<ILlmClient>();
            return await llm.ChatStructuredAsync<T>(model, messages, logContext, onToken: null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (new LlmCallResult { IsSuccess = false, ErrorMessage = ex.Message }, null);
        }
    }

    // Markdown các khối màn + giả định: trường screensMarkdown/assumptions; model lỡ trả theo khuôn spec của system
    // prompt (aiDesignSpecContent) thì đọc trường đó — parser khối chỉ lấy đúng các màn được giao.
    private (string? Markdown, List<string> Assumptions) ReadScreens(BAAiDesignSpecScreensResult? structured, string? content)
    {
        if (!string.IsNullOrWhiteSpace(structured?.ScreensMarkdown))
            return (structured!.ScreensMarkdown, structured.Assumptions ?? new List<string>());
        var parsed = LlmJson.TryDeserialize<BAAiDesignSpecScreensResult>(content ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(parsed?.ScreensMarkdown))
            return (parsed!.ScreensMarkdown, parsed.Assumptions ?? new List<string>());
        return (_responseParser.ReadAiDesignSpec(null, content ?? string.Empty)?.AiDesignSpec.Content, new List<string>());
    }

    // Lời dặn của lượt KHUNG khi spec sinh theo nhiều lượt: viết mọi mục, §6 chỉ một dòng giữ chỗ.
    internal const string SpecSkeletonInstruction =
        "LƯỢT NÀY CHỈ VIẾT KHUNG SPEC. Viết đủ mọi mục theo khung ở system prompt, NGOẠI TRỪ thân từng màn của "
        + "\"## 6. Screens To Generate\": mục 6 chỉ ghi đúng một dòng `(Hệ thống ghép đặc tả từng màn ở các lượt sau)` "
        + "— KHÔNG viết heading `### 6.n` nào. Đặc tả từng màn được viết ở các lượt riêng, đọc lại đúng bản khung này: "
        + "vì vậy mục 8 phải dùng đúng tên màn của bản thiết kế UX, đúng tên trạng thái/field hiển thị (tiếng Anh, Title "
        + "Case) mà các màn sẽ dùng, và nêu đủ mọi chuyển trạng thái/validation/công thức mà các màn cần dẫn chiếu. "
        + "Ngoài dòng giữ chỗ đó, KHÔNG mục nào được nhắc chuyện mục 6 viết/ghép ở lượt sau — spec là bản cuối "
        + "Developer đọc. Trả về JSON đúng định dạng ở system prompt.";

    private const string SkeletonForScreensHeader =
        "\n\n## AI Design Spec — BẢN KHUNG ĐÃ VIẾT (mọi mục trừ thân từng màn của mục 6)\n";

    // Lời dặn của một lượt nhóm màn: đúng các màn được giao, heading không số, dẫn chiếu BR-n của bản khung.
    internal static string ScreensInstruction(IReadOnlyList<string> batch) =>
        "LƯỢT NÀY CHỈ VIẾT ĐẶC TẢ CHI TIẾT CỦA " + batch.Count + " MÀN sau của \"## 6. Screens To Generate\", đúng thứ tự:\n"
        + string.Join("\n", batch.Select(n => "- " + n))
        + "\n\nMỗi màn mở bằng ĐÚNG một dòng heading `### <Tên màn>` chép NGUYÊN tên ở trên (không đánh số — hệ thống "
        + "đánh số), theo sau là các bullet theo luật của mục 6 ở system prompt; trong thân màn KHÔNG dùng heading nào "
        + "khác. Vị trí, độ nổi, điều kiện trạng thái, cách mở form của từng hành động và vai được làm nó đã có trong bản "
        + "thiết kế UX và bảng phân quyền — hệ thống chèn nguyên văn thành mục 6c và 6b — nên KHÔNG kể lại: gọi hành động "
        + "bằng đúng nhãn «…» rồi chỉ viết điều bản thiết kế không có (field của form, validation, điều xảy ra sau khi "
        + "bấm). Dẫn chiếu quy tắc bằng đúng số `BR-n` của mục 8 trong bản khung ở trên — nêu hành vi giao diện rồi ghi "
        + "`(BR-n)`, KHÔNG chép lại phát biểu của rule; điều mục 10 của bản khung đã nêu thì chỉ ghi `(mục 10)`. Dùng "
        + "đúng tên trạng thái, field, vai và giá trị danh mục của bản khung (cùng một thứ phải mang cùng một tên ở mọi "
        + "màn). Giả định MỚI mà lượt này tự đưa (field bắt buộc hay không, chọn từ danh sách hay gõ tay… mà Product "
        + "Brief không nói và mục 10 của bản khung chưa có) ghi vào `assumptions` — mỗi phần tử một câu nghiệp vụ dễ hiểu "
        + "theo luật của mục 10, không gạch đầu dòng — còn trong thân màn chỉ ghi `(mục 10)`. KHÔNG viết màn nào khác, "
        + "KHÔNG viết lại mục nào khác của spec. Trả về MỘT đối tượng JSON gồm `assistantMessage` (một câu), "
        + "`screensMarkdown` (MỘT chuỗi chứa Markdown các khối màn) và `assumptions` (mảng chuỗi, rỗng nếu không có). "
        + "Không thêm chữ ngoài JSON.";

    internal const string ScreensFormatReminder =
        "LƯU Ý ĐỊNH DẠNG: lần trả lời trước không đọc được. Trả về MỘT đối tượng JSON hợp lệ gồm hai trường chuỗi "
        + "`assistantMessage`, `screensMarkdown` và mảng chuỗi `assumptions`; mỗi màn trong `screensMarkdown` mở bằng một dòng `### <Tên màn>`. "
        + "Không lồng object, không dùng thẻ dạng <parameter name=\"…\">, không thêm chữ ngoài JSON.";

    // Yêu cầu của vòng sửa spec: chỉ trả phần CẦN THÊM, ghép theo số mục (xem SpecSectionPatcher).
    internal const string SpecPatchInstruction =
        "Hãy BỔ SUNG các mục bị thiếu nêu trên. KHÔNG xuất lại toàn bộ spec: chỉ trả về những phần cần THÊM, "
        + "mỗi phần gắn với MỘT mục mức 2 đã có trong spec. Trả về MỘT đối tượng JSON gồm `assistantMessage` "
        + "(một câu) và `additions` — mảng các đối tượng `{ \"section\": \"<tiêu đề mức 2 của mục nhận phần thêm, "
        + "chép đúng như trong spec, vd ## 6. Screens To Generate>\", \"markdown\": \"<Markdown nối vào CUỐI mục "
        + "đó>\" }`. Phần thêm phải đúng khuôn của các phần tử cùng loại đã có trong mục (màn hình mới là một khối "
        + "### 6.n với số kế tiếp; quy tắc mới là dòng - BR-n với số kế tiếp, không trùng số đã dùng). Quy tắc mà một "
        + "BR đã có nói tới (dù bằng từ ngữ khác) thì KHÔNG viết BR mới: dùng `\"section\": \"BR-n\"` của rule đó, "
        + "`markdown` là một dòng bổ sung phần còn thiếu — hệ thống gắn nó thành dòng thụt lề dưới BR-n. Không sửa, "
        + "không lặp lại phần đã có. Không trả phần thêm nào cho mục không thiếu gì. Không thêm chữ ngoài JSON.";

    // Lời nhắc định dạng nối vào cuối lượt hỏi lại spec. Nêu đúng lỗi đã gặp: nội dung bị bọc trong thẻ tham số
    // của lời gọi tool thay vì là một chuỗi JSON.
    internal const string SpecFormatReminder =
        "LƯU Ý ĐỊNH DẠNG: lần trả lời trước không đọc được. Trả về MỘT đối tượng JSON hợp lệ gồm đúng hai trường "
        + "chuỗi `assistantMessage` và `aiDesignSpecContent` — toàn bộ Markdown của spec nằm TRONG chuỗi "
        + "`aiDesignSpecContent`. Không lồng object, không dùng thẻ dạng <parameter name=\"…\">, không thêm chữ ngoài JSON.";

    // Đầu phản hồi để ghi vào tiến độ/lỗi — đủ nhận ra hình dạng hỏng mà không đổ cả spec vào log.
    private static string ResponseHead(string? content)
    {
        var text = (content ?? string.Empty).Trim();
        return TextClip.Ellipsize(text, 300);
    }

    /// <summary>
    /// Lượt team dev trigger ở Agent Dashboard: sinh bộ tài liệu kỹ thuật (BRD/SRS/FSD/UserStories) từ
    /// Product Brief + AI Design Spec ĐÃ DUYỆT của phiên bản requirement mới nhất. Ghi thẳng vào phiên
    /// bản đó (đã duyệt) — không qua cổng draft như luồng phía user.
    /// </summary>
    public async Task GenerateTechnicalDocsAsync(Guid projectId, Action<string, string, string?>? onProgress = null, Action<string>? onToken = null, Guid? workflowRunId = null, string? revisionFeedback = null, CancellationToken cancellationToken = default)
    {
        void Report(string kind, string message, string? detail = null) => onProgress?.Invoke(kind, message, detail);

        Report("setup", Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync"));

        var brdTemplate = _templateService.GetBrdTemplate();
        var srsTemplate = _templateService.GetSrsTemplate();
        var fsdTemplate = _templateService.GetFsdTemplate();
        var userStoriesTemplate = _templateService.GetUserStoriesTemplate();

        var project = await _db.Projects
            .Include(x => x.Documents)
            .FirstOrDefaultAsync(x => x.Id == projectId, cancellationToken)
            ?? throw new InvalidOperationException($"Project not found: {projectId}.");

        var ba = await _agentResolver.GetRequiredAsync(cancellationToken);
        var model = ba.AiModel!;

        // Phiên bản requirement đã duyệt mới nhất (V{n}). Không có ⇒ chưa Approve, không thể sinh tài liệu kỹ thuật.
        var latestVersion = project.Documents
            .Where(x => x.VersionName.StartsWith("V"))
            .Select(x => x.VersionName)
            .OrderByDescending(v => int.TryParse(v.Replace("V", ""), out var n) ? n : 0)
            .FirstOrDefault()
            ?? throw new InvalidOperationException(Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync.2"));

        var productBrief = ProjectDocumentLookup.GetContent(project, _artifactCatalog.ProductBrief.FileName, latestVersion);
        var aiDesignSpec = ProjectDocumentLookup.GetContent(project, _artifactCatalog.AiDesignSpec.FileName, latestVersion);

        Report("thinking", Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync.3"));

        // BRD/SRS có mục stakeholder/đơn vị liên quan: đưa bối cảnh tổ chức + đơn vị yêu cầu để các mục đó
        // mang tên phòng ban/HoD thật từ HR thay vì "TBD". Bản cho bước soạn tài liệu, như AI Design Spec.
        var organizationContext = await _orgContext.BuildDocumentContextAsync(project.OrgUnitCode, cancellationToken);

        var prompt = _promptBuilder.BuildTechnicalDocs(
            project,
            productBrief,
            aiDesignSpec,
            ProjectDocumentLookup.GetContent(project, "BRD.docx", latestVersion),
            ProjectDocumentLookup.GetContent(project, "SRS.docx", latestVersion),
            ProjectDocumentLookup.GetContent(project, "FSD.docx", latestVersion),
            ProjectDocumentLookup.GetContent(project, "UserStories.docx", latestVersion),
            brdTemplate,
            srsTemplate,
            fsdTemplate,
            userStoriesTemplate,
            organizationContext,
            revisionFeedback);

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, _promptTemplateService.Get("BusinessAnalyst/technical-docs.v1.md")),
            new(ChatRole.User, prompt)
        };

        Report("tool", Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync.4"));

        var (callResult, structuredDraft) = await _llm.ChatStructuredAsync<BARequirementDocxResult>(
            model, messages, new ModelCallLogContext(projectId, ba, "BATechnicalDocs", workflowRunId), onToken, cancellationToken);

        if (!callResult.IsSuccess)
        {
            var detail = callResult.ErrorMessage ?? callResult.Content;
            Report("error", Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync.5"), detail);
            throw new InvalidOperationException($"LLM call failed: {detail}");
        }

        Report("observation", Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync.6"));

        var result = structuredDraft != null
            ? _responseParser.Normalize(structuredDraft)
            : _responseParser.Parse(callResult.Content, project, productBrief);

        Report("tool", Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync.7"));

        // Ghi chú nguồn gốc cho lịch sử revision: phân biệt lần sinh thường với vòng "Yêu cầu chỉnh sửa"
        // (kèm chính nhận xét của người duyệt — nhìn lịch sử là biết bản này sửa vì lý do gì).
        var revisionChangeNote = string.IsNullOrWhiteSpace(revisionFeedback)
            ? Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync.8", latestVersion)
            : Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync.9", revisionFeedback);

        await _documentGenerator.GenerateTechnicalDocs(project, ba.Id, latestVersion, result, revisionChangeNote);
        await _db.SaveChangesAsync(cancellationToken);

        Report("final", Loc.T("RequirementDocsService.GenerateTechnicalDocsAsync.10", latestVersion), null);
    }
}
