# Mô hình dữ liệu

`Data/AppDbContext.cs` khai báo **34 DbSet**. Điểm chung cần biết trước:

- **Mọi cột `DateTime` được chuẩn hóa `Kind=Utc` khi đọc** (`UtcDateTimeConverter`) để JSON trả ra có hậu tố `Z` — tránh lệch múi giờ trên client.
- **Hầu hết enum lưu dạng chuỗi** (tên enum, ví dụ `'WaitingForHuman'`) — dễ đọc trong DB và bền khi chèn giá trị enum mới. ⚠️ Vì vậy **đừng đổi tên giá trị enum đã có dữ liệu**.
- **`AiModel.ApiKey` được mã hóa AES** bằng value-converter gắn `AesApiKeyProtector`. Protector **bắt buộc là Singleton** (EF cache model toàn cục, converter capture instance đầu tiên) — đừng đổi lifetime, đừng bật `AddDbContextPool`.

## Bản đồ các bảng

### Nhóm lõi: Project & Agent

| Bảng | Vai trò | Điểm đáng chú ý |
|---|---|---|
| `AgentChecklistItem` | Một bài học trong "checklist học được" của MỘT vai (`AgentId` là khóa phân biệt): `DepartmentCode` (mã phòng ban của đơn vị yêu cầu; null = mọi dự án — bài học của vai kỹ thuật LUÔN null), `Text` (phần duy nhất vào prompt), `Rationale`/`Evidence` (vì sao rút ra — chỉ cho trang quản trị), `SourceKind` (`Conversation` / `BriefNote` / `PocFeedback` cho BA, `StageRevision` cho vai kỹ thuật, cộng `SpecAssumption` **di sản** — cổng xác nhận giả định đã gỡ nên không còn mục mới nào mang nguồn này, chỉ các bài học cũ; bằng chứng của vòng harvest đã sinh ra mục; xem [requirement-flow.md](requirement-flow.md#vòng-học-chạy-ở-cổng-duyệt) và [delivery-pipeline.md](delivery-pipeline.md#học-từ-nhận-xét-ở-cổng-duyệt))/`SourceProjectId`, `Status` (`Active` / `Pending` — mới gặp ở một dự án, chưa vào prompt / `DisabledByUser` — danh sách cấm / `DisabledByOverflow` — bị đẩy ra vì đầy / `Merged` — đã gộp vào mục `MergedIntoId`), `ProjectCount` + `LastSeenAt` (số dự án khác nhau đã gặp khoảng trống này và lần gặp gần nhất — ra **điểm** của mục), `ConsolidatedAt` (null = chưa vòng gộp nào xét) | Trần 25 mục đang dùng mỗi bucket; vượt thì mục **điểm thấp nhất** tự chuyển `DisabledByOverflow` (vẫn thấy, bật lại được, tự quay lại khi được gặp lại). FK dự án nguồn là `SetNull` — xóa dự án không xóa bài học. Cơ chế chống trùng: [requirement-flow.md](requirement-flow.md#chống-trùng-và-nhiễu-khi-checklist-lớn-dần). |
| `AgentChecklistSightings` | Mỗi lần một dự án gặp lại khoảng trống của một `AgentChecklistItem`: `ItemId`, `ProjectId`, `SourceKind`, `Evidence` (trích bằng chứng của lần gặp đó), `SeenAt` | Unique `(ItemId, ProjectId)` ⇒ số dòng của một mục = số dự án khác nhau đã chứng thực nó. FK tới mục `Cascade`; `ProjectId` **cố ý không FK** (một đường cascade nữa từ `Projects` là multiple-cascade-path trên SQL Server) — dự án bị xóa thì id treo, trang quản trị chỉ còn số đếm. Vòng gộp chuyển dòng của mục bị gộp sang mục giữ lại |
| `Projects` | Dự án — gốc nối tới tài liệu, hội thoại, workflow | Ngoài metadata còn mang **bộ nhớ của luồng BA**: `ConversationSummary` + `SummarizedTurnCount` (tóm tắt hội thoại dài), `BriefApprovedTurnCount` (số lượt hội thoại tại lần Approve gần nhất — mốc để khung chat gộp phần trước đó vào tóm tắt và chuyển sang [chế độ yêu cầu thay đổi](requirement-flow.md#sau-approve-khung-chat-chuyển-sang-chế-độ-yêu-cầu-thay-đổi), và để vòng soạn Brief nén phần transcript trước đó), `UserMemoryHarvestedTurnCount`, `FlowMapDraftedTurnCount` và `UxDesignedTurnCount` (số lượt hội thoại mà lượt ráp bảng luồng / lượt thiết kế UX gần nhất đã đọc — bấm lại "Write Requirement" mà hội thoại không thêm lượt nào thì không ráp/thiết kế lại: xem [requirement-flow.md](requirement-flow.md#thứ-tự-soạn-ở-write-requirement-luồng--báo-cáo--thiết-kế--phân-quyền)), `RequirementCoverageMap` + `CoverageHarvestedTurnCount` (bản đồ bao phủ 11 nhóm thông tin, lưu **JSON** — `CoverageMapDocument`: mỗi dòng có `label`, `core`, `status` và `known` = **mảng chuỗi** những điều đã ghi nhận, mỗi ý một phần tử, chở trạng thái MỚI NHẤT chứ không phải nhật ký; không còn trường `evidence` — xem [requirement-flow.md](requirement-flow.md#known-là-danh-sách-và-không-còn-trường-evidence)), `OpenQuestions` (danh sách CÂU HỎI của cuộc phỏng vấn — ghi bởi **cùng lượt distill** với `RequirementCoverageMap` và theo cùng con trỏ `CoverageHarvestedTurnCount`; lưu **JSON** `OpenQuestionDocument`: mỗi mục có `group` = nhãn bản đồ, `text`, `status` (`MỞ`/`ĐÃ TRẢ LỜI`) và `answer`; đọc/ghi qua `InterviewOutlookParser`), `CoverageUndoSnapshot` (ảnh chụp JSON của hai cột trên + con trỏ `CoverageHarvestedTurnCount` ngay TRƯỚC lượt distill gần nhất — chỉ đường sửa/soạn lại lượt user cuối đọc nó, xem [requirement-flow.md](requirement-flow.md#-sửa--đổi-câu-rồi-trả-lời-lại)), `ConversationStartedAtUtc` (mốc "＋ New Chat" gần nhất — timeline trang Requirements ẩn các workflow run đã kết thúc tạo trước mốc này, xem [requirement-flow.md](requirement-flow.md#-new-chat-lưu-trữ-hội-thoại-và-ẩn-run-cũ)), `ChecklistGapHarvested` (lưới đỡ rà hội thoại đã tiêu lời gọi duy nhất của nó chưa) + `PendingChecklistHarvestVersion` (hàng đợi học mở ở mốc duyệt Product Brief — tên bản vừa duyệt) và `PendingPocFeedbackHarvest` (cờ hàng đợi học mở ở mốc duyệt bản demo; xem [requirement-flow.md](requirement-flow.md#vòng-học-chạy-ở-cổng-duyệt)); và **nghiệm thu bản demo** `PocAcceptedAtUtc` + `PocAcceptedBy` (null = người yêu cầu chưa xác nhận POC đạt). `CreatedByUsername` để lọc "chỉ thấy project mình tạo"; `OrgUnitCode` (không FK) gắn đơn vị yêu cầu — **bắt buộc khi tạo project** (`CreateProjectUseCase`), cột vẫn nullable vì dự án tạo trước khi có luật này có thể trống; `IsUseBoschTemplate` (mặc định true) do TeamDev đổi ở Agent Dashboard, cùng popup với `BackendGitUrl`/`FrontendGitUrl` và cấu hình Git của bước bàn giao: `GitBaseBranch` (nhánh đích PR, null = `main`), `GitUsername`, `GitAccessToken` (**mã hóa** như `AiModel.ApiKey`) — xem [delivery-pipeline.md](delivery-pipeline.md#tài-khoản-git-và-nhánh-đích-của-dự-án). **Không có cột `Status`** — chặng của dự án được suy ra từ hội thoại/tài liệu/dấu nghiệm thu, xem [overview.md](overview.md#chặng-của-dự-án-projectstatus) |
| `Agents` | "Nhân sự AI": `RoleKey` (BusinessAnalyst/TechLead/Developer/Tester/UiUx), `AiModelId`, `Color` (model riêng cho [lượt trọng tài](requirement-flow.md#lượt-trọng-tài-interviewjudge) không nằm ở đây mà ở suất `ModelSlot.Judge` của bảng `ModelSlotAssignments`) | System prompt **không lưu DB** — nạp từ `Prompts/{RoleKey}/instruction.md` qua `AgentPromptBuilder`. FK `AiModelId` là `Restrict` (không xóa được model đang dùng) |
| `AiModels` | Danh mục model LLM: `ModelId`, `Endpoint`, `ApiKey` (mã hóa), `ContextWindow`, đơn giá Input/**CachedInput**/Output per-1M-token (decimal 18,6) | Đơn giá là đầu vào của trang Usage + Budget guard. Model tự host giá 0 ⇒ chi phí 0. `CachedInputPricePerMillionTokens` = 0 nghĩa là **chưa khai báo** ⇒ token cache tính theo giá input đầy đủ ([cached input](llm-and-prompts.md#cached-input-token-prompt-đọc-lại-từ-cache)). `DisablePromptCache` và `StickySessionRouting` (cả hai mặc định `false`) tắt việc xin cache / bật sticky session của Bosch Model Farm cho Claude trên Vertex — xem [llm-and-prompts.md](llm-and-prompts.md#claude-trên-vertex-ai-bosch-model-farm-endpoint-2). `ReasoningEffort` (chuỗi enum `ReasoningEffortSetting`, mặc định `Default` = không gửi gì) là mức suy luận đi kèm mọi lời gọi của model — xem [llm-and-prompts.md](llm-and-prompts.md#mức-suy-luận-theo-model-reasoning-effort) |
| `ModelSlotAssignments` | Model gán cho một [suất model dùng chung](llm-and-prompts.md#suất-model-dùng-chung-model-theo-vai-trò): `Slot` (`ModelSlot`, chuỗi — **khoá chính**, nhiều nhất một dòng mỗi suất), `AiModelId`, `UpdatedByUsername`, `UpdatedAt`. Không có dòng = suất chưa khai ⇒ lời gọi chạy model của agent gọi nó | FK `AiModelId` là `Cascade` — xoá model thì dòng đi theo, suất lùi về "chưa khai" thay vì chặn việc xoá |
| `ToolDefinitions` | Danh mục tool (đồng bộ từ code khi khởi động) | Unique index `(ServiceType, MethodName)` |
| `AgentTools` | Bảng nối agent ↔ tool được phép dùng | Khóa chính kép `(AgentId, ToolDefinitionId)` |

### Nhóm tài liệu & hội thoại

| Bảng | Vai trò | Điểm đáng chú ý |
|---|---|---|
| `ProjectDocuments` | Tài liệu sinh ra (ProductBrief/AIDesignSpec/BRD/SRS/FSD/UserStories...): `Folder`, `VersionName`, `FileName`, `FilePath`, `Content`; riêng Product Brief có thêm `FlowMapSnapshot` + `UxBlueprintSnapshot` — ảnh chụp bảng luồng và bản thiết kế UX đúng lúc soạn bản đó, nguồn của [tab "Trực quan"](requirement-flow.md#tab-trực-quan-của-popup-product-brief) (null ở tài liệu khác và ở bản soạn trước khi có tab); AI Design Spec cũng mang `UxBlueprintSnapshot` — bản thiết kế mà spec đó được viết theo, nguồn để [dựng POC từ đặc tả màn hình](workspace-and-poc.md#định-dạng-spec-đặc-tả-màn-hình-ir) (`PocBlueprintSource`; bản cũ không có thì đọc bản thiết kế hiện hành) | Cascade theo Project. **`VersionName` là cờ duyệt duy nhất**: `draft` (`ProjectDocument.DraftVersion`) = bản nháp, `V{n}` = đã duyệt — không có cột bool riêng; truy vấn viết thẳng `VersionName != ProjectDocument.DraftVersion` |
| `ProjectDocumentRevisions` | **Lịch sử nội dung** mỗi lần document bị ghi đè CÓ thay đổi — snapshot đầy đủ + `ChangeNote` nguồn gốc | Chốt chặn duy nhất tạo revision là `RequirementDocumentGenerator.UpsertDocument`. Diff tính lúc xem bằng `DocumentDiffService` (DiffPlex, theo dòng). Unique `(DocumentId, RevisionNumber)` |
| `ProjectSourceFiles` | Tài liệu nguồn user upload cho BA đọc (ảnh / PDF / Word .docx / Excel-CSV / trang HTML — `Kind` lưu dạng chuỗi `Image`/`Pdf`/`Spreadsheet`/`Document`/`Html`) — `ExtractedText` do `ProjectSourceIngestor` trích; PDF **scan** không có text thì lấy ảnh nhúng từng trang ra `page-{n}.png`, còn trang PDF **có text** cũng như Word có **hình nhúng** (screenshot, sơ đồ) thì lấy các hình đủ lớn ra `figure-{n}.png` cạnh file gốc (`ScannedPageImageCount` đếm TỔNG cả hai loại) cho model vision | Cascade theo Project |
| `AgentConversations` | Từng lượt hội thoại user ↔ BA trong project (bàn giao của agent delivery nằm ở `AgentTasks.Output`, không ở đây) | Project FK Cascade, Agent FK **Restrict** (xóa agent không wipe lịch sử). Index `(ProjectId, ArchivedAt, CreatedAt)` khớp global filter `ArchivedAt IS NULL` + thứ tự đọc hội thoại (kể cả poll "BA trả lời chưa") |
| `AgentModelCallLogs` | Log **mỗi lời gọi model**: request/response JSON, token (kể cả `CachedPromptTokens` — phần prompt provider đọc lại từ cache — và `CacheWritePromptTokens` — phần prompt provider vừa ghi vào cache ở lời gọi đó, Anthropic `cache_creation_input_tokens`; cả hai nằm **trong** `PromptTokens` và rời nhau, 0 khi endpoint không báo), thời lượng, nhịp stream (`FirstByteMs`/`MaxStreamGapMs`), `Endpoint` (URL của bản ghi AI Models phục vụ lời gọi, chụp lúc gọi), `Purpose`, `WorkflowRunId` (cột nhóm, cố ý không FK). Ảnh đã gửi kèm chỉ được **mô tả** trong `RequestJson` (tên/kiểu/dung lượng/số thứ tự), bytes nằm trên đĩa — xem ["Ảnh trong call log"](requirement-flow.md#tài-liệu-nguồn-ảnh-và-call-log) | Nguồn dữ liệu của trang Usage, popup AI Call Logs, Delivery Quality, [kiểm toán trọng tài](supporting-features.md#kiểm-toán-trọng-tài). Index `(Purpose, CreatedAt)` INCLUDE `(ModelId, IsSuccess)` cho kiểm toán lấy mẫu/đếm theo mục đích mà không quét cả bảng; `(ProjectId, AgentId, CreatedAt)` INCLUDE các cột token cho poll số liệu agent của Agent Dashboard; `CreatedAt` INCLUDE `(ProjectId, ModelId, Endpoint, PromptTokens, CachedPromptTokens, CompletionTokens, IsSuccess)` cho BudgetGuard và Delivery Quality |

### Nhóm workflow

| Bảng | Vai trò | Điểm đáng chú ý |
|---|---|---|
| `WorkflowRuns` | Một lần chạy quy trình cho project: `Kind` (`WorkflowRunKind`, chuỗi: `RequirementDraft` / `RequirementDesignSpec` / `Delivery` — cột DUY NHẤT để code nhận diện loại run; `Name` chỉ là nhãn cho người đọc, đừng so chuỗi), `Status` (Queued/Running/WaitingForHuman/Completed/Failed/Canceled), `CurrentStage` (`WorkflowStageKey`) | Cascade theo Project; index `(ProjectId, Status, CreatedAt)` |
| `AgentTasks` | Một đầu việc giao cho một agent trong run: `Type`, `Status`, `Input`, `Output`, `Error`, `Attempt`, `RevisionFeedback` (null = task thường), `PendingLessonHarvest` (hàng đợi chắt nhận xét thành bài học cho vai — xem [delivery-pipeline.md](delivery-pipeline.md#học-từ-nhận-xét-ở-cổng-duyệt)) | Agent FK `SetNull`, Project FK `Restrict`. **Index `(Status, CreatedAt)` phục vụ worker poll mỗi 2s** — đừng xóa |
| `AgentRunCheckpoints` | **Điểm dừng bền của lượt agent** — nhiều nhất một dòng mỗi task (`TaskId` vừa là khoá chính vừa là FK), ghi đè sau mỗi bước, xoá khi task `Completed`: `MessagesJson` (hội thoại agent ↔ model ↔ tool mà lời gọi kế tiếp phải gửi), `CompletedSteps` (số lời gọi model đã thành công; 0 = không có gì để nối), `ModelId` (model đã chạy các bước đó), `UpdatedAt`. Nhờ nó "Thử lại" chạy tiếp đúng bước bị hỏng — xem [delivery-pipeline.md](delivery-pipeline.md#thử-lại-là-chạy-tiếp-checkpoint-của-lượt-agent) | FK tới `AgentTasks` `Cascade`. `MessagesJson` **mã hoá at rest** (cùng converter với `AgentModelCallLog.RequestJson` — nó chứa lại nguyên văn spec và kết quả tool) |

### Nhóm người dùng & bảo mật

| Bảng | Vai trò | Điểm đáng chú ý |
|---|---|---|
| `AppUsers` | Tài khoản đăng nhập: `Username` (unique), `DisplayName`, `OrgUnitName` (đồng bộ từ claim `department` của SSO), `UserMemory` (hồ sơ cá nhân hóa BA học được), tùy chọn thông báo (`NotifyInApp/ByEmail/OnGate/OnCompleted/OnFailed`, `Email`) | **Không có cột mật khẩu và không có cột vai trò** — cả hai do provider ngoài quyết định: vai trò chỉ sống trong claim của phiên đăng nhập (xem [screens-and-permissions.md](screens-and-permissions.md#xác-thực--hai-chế-độ-không-có-mật-khẩu-trong-app)). Chưa có UI tạo user — seed 4 tài khoản cố định |
| `RolePermissions` | Cấp quyền `(Role, Permission)` — cấu hình runtime ở popup Permissions (trang User Roles). `Role` là **tên role IdentityServer** đã chuẩn hoá (chuỗi tự do ≤ 200, vd `HCP_IDEAAPP_API.ITA.ADMIN` — không phải enum, xem [screens-and-permissions.md](screens-and-permissions.md#ma-trận-quyền-theo-role-identityserver)); `Permission` là enum lưu chuỗi | Unique `(Role, Permission)`. Admin luôn có `AdministrationManageRoles` dù không có dòng (chống tự khóa). **Bỏ một giá trị enum quyền thì migration phải xoá các dòng của nó** — đọc lại một chuỗi không còn trong enum là ném lỗi khi nạp quyền (`DELETE FROM RolePermissions WHERE Permission = '<tên>'`). Dòng của role đã mất bên IS4 bị xoá khi mở trang User Roles (trừ Admin) |
| `AuditLogs` | Nhật ký thay đổi cấu hình (Settings/Roles/Agent/Model/Prompt): actor, before/after JSON | Ghi qua `IAuditLogger` |
| `SystemLogs` | Log ứng dụng mức Warning trở lên chép từ Serilog: `Timestamp`, `Level` (`SystemLogLevel`, chuỗi), `SourceContext`, `Message`, `Exception`, `RequestPath`, `Properties` (JSON) — xem [operations.md](operations.md#log-warningerror-trong-db-màn-system-logs) | Khoá `long` tự tăng (bảng chỉ chèn nối đuôi). Index `Timestamp` và `(Level, Timestamp)`. Ghi bởi `DatabaseLogWriter`, tự xoá dòng quá `DatabaseLog:RetentionDays`. **Không** mã hoá at rest |

### Nhóm vệ tinh

| Bảng | Vai trò |
|---|---|
| `Feedbacks` + `FeedbackAttachments` | Phản hồi người dùng toàn app (bug/góp ý/trải nghiệm) kèm file đính kèm; file gốc lưu đĩa ở `{AgentWorkspace:RootPath}/.feedback-uploads/{feedbackId:N}/` (trần 50MB/file, 8 file — hằng số trong `FeedbackAttachmentStore`), DB chỉ giữ metadata + đường dẫn tuyệt đối |
| `OrgUnits` + `Associates` | Dữ liệu tổ chức (orgUnit, nhân sự) đồng bộ hằng ngày từ employee-api — nguyên liệu cho `OrganizationContextService`, cây `OrgChart`, ô gợi ý người nhận. Xem [bên dưới](#orgunits--associates--đồng-bộ-từ-employee-api) |
| `Notifications` | Thông báo in-app (chuông): `ReadAt` là cờ đã đọc duy nhất (null = chưa đọc); index `(RecipientUsername, ReadAt, CreatedAt)` |
| `EvalScenarios` / `EvalRuns` / `EvalResults` | Prompt eval harness (golden set + LLM-judge). Model/scenario tham chiếu bằng **Guid + snapshot tên, không FK** — xóa không mất lịch sử điểm |
| `JudgeAuditRuns` / `JudgeAuditCases` | [Kiểm toán trọng tài](supporting-features.md#kiểm-toán-trọng-tài): một run lấy mẫu các lượt trọng tài đã log (`Purpose`, `SourceModelId`, `From`/`To`, `SampleSize`), có/không model ứng viên chạy lại, một model trọng tài phân xử; mỗi case giữ phán quyết đã lưu / chạy lại / đáp án chuẩn dạng **danh sách khẳng định** `[{field, key}]` + lời giải thích của trọng tài. `Status` dùng chung `EvalRunStatus`. Model tham chiếu bằng Guid + snapshot tên, không FK; `SourceLogId` trỏ log gốc **không FK** (log bị xoá theo project). Các cột chở chữ hội thoại (`*ClaimsJson`, `ArbiterNotes`) **mã hoá at rest**; đầu vào của lượt trọng tài **không** chép sang — đọc lại từ log lúc xem. Case → Run `Cascade` |
| `PromptTemplateVersions` | Phiên bản prompt chỉnh runtime (Prompt Studio): snapshot đầy đủ, unique `(PromptKey, VersionNumber)`, tối đa một `IsActive` mỗi key |
| `PocComments` | **Lịch sử ghi chú của người review** — hai nguồn chung một bảng theo `Target`: `Poc` (ghim lên phần tử trong POC: màn hình + nhãn + CSS selector + vị trí) và `Brief` (ghim lên một đoạn bản xem trước Product Brief, đoạn trích ở `Quote`). `Open` → Send note ở trang POC Review, nhóm "chỉnh demo" → vòng sửa POC → `Sent` (không gửi lặp) → `Addressed`; ghi chú chỉnh trình bày bị hoãn vì cùng lượt gửi có điểm về Requirement đi `Open` → `Deferred` → (vòng dựng mới bản demo chạy xong) `Sent` → `Addressed` — xem [workspace-and-poc.md](workspace-and-poc.md#ghi-chú-chỉnh-trình-bày-bị-hoãn-tới-bản-demo-dựng-lại); ghi chú POC gửi về Requirement đi `Open` → `RoutedToRequirement` → (vòng dựng mới bản demo chạy xong) `Addressed`. Góp ý khách ghi qua link chia sẻ bắt đầu ở `GuestDraft` (bản nháp chỉ khách thấy) và sang `Open` khi khách bấm Send Note; `PocShareLinkId` (cột trơn, không FK — cả hai bảng đã cascade theo `Projects`, thêm FK là "multiple cascade paths" trên SQL Server) đóng dấu link đã ghi — xem [workspace-and-poc.md](workspace-and-poc.md#bản-nháp-của-khách-và-send-note). Trang review chiếu các giá trị này thành ba trạng thái Draft / Waiting / Apply (`PocNoteDisplayStatus`), không có cột riêng. `BriefVersion` đóng dấu bản Brief mà ghi chú nói VỀ; `Route` là đường đã gửi (`FixPoc`/`Requirement`/`Design`, null = chưa gửi; `Design` = góp ý thiết kế màn hình, đi vào bản thiết kế UX rồi cùng vòng đời với `Requirement`) — tách khỏi `Status` (vòng đời); `RevisionTaskId` trỏ vòng sửa đã xử lý nó. Bỏ một ghi chú ĐÃ TỪNG GỬI ĐI là `WithdrawnAtUtc`/`WithdrawnByUsername` (thu hồi mềm, dòng ở lại DB nhưng rời bảng ghi chú); ghi chú chưa gửi đường nào thì bị **xoá thật**. Index `(ProjectId, Status, CreatedAt)` cho đường làm việc, `(ProjectId, BriefVersion, CreatedAt)` cho lọc theo phiên bản, `(ProjectId, PocShareLinkId)` cho trang khách |
| `PocShareLinks` | Link chia sẻ bản demo cho người **không có tài khoản** (sếp, người dùng cuối): `Token` (base64url 32 byte, unique), `Label`, `ExpiresAtUtc` (**bắt buộc**), `RevokedAtUtc`. Ba lớp giới hạn: chỉ mở đúng demo của một project, luôn có hạn dùng, thu hồi được. Token lưu nguyên văn để copy lại link — đánh đổi có chủ ý, chấp nhận được vì thứ nó mở ra là demo dữ liệu giả |
| `PocVariants` | **Biến thể POC thử model** (thí nghiệm của Admin, không thuộc run nào): `AiModelId` + `ModelLabel` (snapshot `ModelId` lúc bấm), `SourceTaskId` (task `PocPreview` dựng mới bản chính — đầu vào chung, cố ý không FK), `Status` (`Queued`/`Running`/`Completed`/`Failed`, chuỗi), `RequestedBy`, thời điểm, `Error`, `Output` (bàn giao cắt 4000 ký tự), và chi phí CHỐT lúc xong: `ModelCalls`, `PromptTokens`, `CompletionTokens`, `CostUsd` (decimal 18,6). Bản demo + kết quả tự kiểm nằm trên đĩa ở thư mục riêng, không trong DB — xem [workspace-and-poc.md](workspace-and-poc.md#thử-model-khác-cho-developer-biến-thể-poc). Index `(ProjectId, CreatedAt)` cho bảng so sánh, `(Status, CreatedAt)` cho worker poll |

## Migration

- Đổi entity ⇒ `dotnet ef migrations add <Tên>`; `DbInitializer` tự `MigrateAsync` lúc khởi động (SqlServer).
- Lịch sử migration bắt đầu từ **baseline `v1`** — một migration DUY NHẤT dựng toàn bộ schema hiện tại, sau đó là các migration tiến bình thường. App chưa rollout nên không giữ migration dữ liệu cho DB cũ: DB dựng trước baseline phải xoá và dựng lại. Khi cần sinh migration, để `ConnectionStrings:DefaultConnection` có giá trị (mặc định) — **đừng** đặt `ConnectionStrings__DefaultConnection` rỗng — để nó sinh theo provider SqlServer (không phải Sqlite).
- Sqlite **không chạy migration** (dùng `EnsureCreated`) ⇒ đổi schema khi dev Sqlite = xóa file `ICOGenerator.db*` để dựng lại.

---

## ERD mức cao

```mermaid
erDiagram
    Project ||--o{ ProjectDocument : has
    ProjectDocument ||--o{ ProjectDocumentRevision : has
    Project ||--o{ ProjectSourceFile : has
    Project ||--o{ AgentConversation : has
    Project ||--o{ WorkflowRun : has
    Project ||--o{ AgentTask : has
    Project ||--o{ AgentModelCallLog : has

    WorkflowRun ||--o{ AgentTask : contains
    Agent ||--o{ AgentTask : assigned
    Agent ||--o{ AgentConversation : writes
    Agent ||--o{ AgentModelCallLog : logs

    AiModel ||--o{ Agent : powers
    Agent ||--o{ AgentTool : has
    ToolDefinition ||--o{ AgentTool : assigned

    Feedback ||--o{ FeedbackAttachment : has
    EvalRun ||--o{ EvalResult : has
    Project ||--o{ PocVariant : experiments
    AiModel |o--o{ PocVariant : tried
```

## Core project schema

```mermaid
erDiagram
    Project {
        Guid Id PK
        string Name
        string Description
        string BackendGitUrl
        string FrontendGitUrl
        string GitBaseBranch
        string GitUsername
        string GitAccessToken_encrypted
        bool IsUseBoschTemplate
        string CreatedByUsername
        string OrgUnitCode
        string ConversationSummary
        int SummarizedTurnCount
        int BriefApprovedTurnCount
        int UserMemoryHarvestedTurnCount
        bool ChecklistGapHarvested
        string PendingChecklistHarvestVersion
        bool PendingPocFeedbackHarvest
        string RequirementCoverageMap
        int CoverageHarvestedTurnCount
        string CoverageUndoSnapshot
        DateTime CreatedAt
    }

    ProjectDocument {
        Guid Id PK
        Guid ProjectId FK
        Guid AgentId FK "optional"
        string Folder
        string VersionName
        string FileName
        string Content
        string FilePath
        int TokenUsed
        string FlowMapSnapshot "Product Brief"
        string UxBlueprintSnapshot "Product Brief, AI Design Spec"
        DateTime CreatedAt
    }

    ProjectDocumentRevision {
        Guid Id PK
        Guid ProjectDocumentId FK
        int RevisionNumber
        string Content
        string ChangeNote
        string VersionName
        DateTime CreatedAt
    }

    ProjectSourceFile {
        Guid Id PK
        Guid ProjectId FK
        SourceFileKind Kind
        string FileName
        string ContentType
        long SizeBytes
        string StoredPath
        string ExtractedText
        string ColumnMap
        int PageCount
        bool IsVisionSource
        int ScannedPageImageCount
        string VisionSummary
        string UploadedByUserId
        DateTime CreatedAt
    }

    AgentConversation {
        Guid Id PK
        Guid ProjectId FK
        Guid AgentId FK
        string Role
        string Message
        string Suggestions
        string Questions
        string ColumnMap
        bool ReadinessVerified
        bool SourceRequested
        bool MentionsSource
        bool OffTopic
        DateTime CreatedAt
    }

    Project ||--o{ ProjectDocument : Documents
    ProjectDocument ||--o{ ProjectDocumentRevision : Revisions
    Project ||--o{ ProjectSourceFile : SourceFiles
    Project ||--o{ AgentConversation : Conversations
```

### Ghi chú thiết kế

- `Project.OrgUnitCode` không FK tới `OrgUnits` để project cũ vẫn giữ nhãn lịch sử nếu dữ liệu HR bị đồng bộ lại/xóa.
- `ProjectDocumentRevision` có unique index `(ProjectDocumentId, RevisionNumber)` để bảo toàn thứ tự version.
- `ProjectSourceFile.ExtractedText` và `VisionSummary` là LOB, dùng cho context BA/vision (ảnh trang/hình nằm trên đĩa cạnh file gốc, chỉ đếm ở `ScannedPageImageCount`).
- `ProjectSourceFile.ColumnMap` (JSON `SourceColumnNote[]`) là **bảng cột đã chốt** cho nguồn bảng tính: cột nào ứng dụng mới dùng và nghĩa của nó. BA chốt và hệ thống lưu ngay ở lượt đọc file; người dùng sửa được qua "Xem / sửa bảng cột". `SourceContextBuilder` gắn nó vào ngữ cảnh mọi lượt chat, `RealSampleDataReader` lọc dữ liệu mẫu theo nó — xem [requirement-flow.md](requirement-flow.md#bảng-cột-chốt-phạm-vi-cột-của-file-bảng-tính). **Không** mã hóa at rest, cùng lý do với `ExtractedText` nằm cạnh nó dưới dạng plaintext.
- `AgentConversation.ColumnMap` đánh dấu lượt đọc file nào mang bảng cột (để bong bóng của lượt đó mở được "Xem / sửa bảng cột") và giữ **bản BA chốt lúc đó**; nó là nội dung hội thoại nên **có** mã hóa at rest như `Message`/`Suggestions`/`Questions`.
- `AgentConversation.SourceRequested` đánh dấu lượt BA **là một lời nhờ gửi tài liệu nguồn** (`SourceRequestTurn`) — kể cả lời mời chung chung của lượt mở đầu (prompt bắt lượt đó có nút 📎). Phanh "không giục file lần hai" **không** đọc cột này một mình mà đọc **cặp** (lượt user `MentionsSource` → lượt BA `SourceRequested`, `SourceRequestTurn.AnsweredMention`): chỉ lời xin đáp đúng một lượt người dùng nhắc nguồn mới đốt suất. Trước đây nó dò cụm `"📎"`/`"đính kèm"`/`"gửi giúp"` trên mọi lượt BA trong cửa sổ hội thoại — tức app đoán lại chính chuỗi `SourceRequestTurn.Message` mà nó tự phát ra, nên một lượt khai thác bình thường mang đúng hai chữ đó là khoá vĩnh viễn đường xin file, còn sửa câu `Message` là mất dấu mọi lượt đã xin. Cờ được suy MỘT LẦN lúc ghi lượt, từ bản CHỐT (cùng khuôn với `ReadinessVerified`) — phép dò chữ vẫn còn ở đúng chỗ đó vì lượt xin file có thể do chính model tự viết, nhưng nó không quét lại lịch sử ở mọi lượt sau nữa. Fail-open: mặc định `false` ⇒ lượt không mang cờ cùng lắm khiến BA xin thêm một lần.
- `AgentConversation.MentionsSource` (lượt **user**) đánh dấu lượt người dùng **nhắc tới một nơi dữ liệu đang nằm sẵn và đính kèm được** (file Excel, bảng tính, biểu mẫu…) — phán quyết `userMentionsExistingSource` của [lượt trọng tài](requirement-flow.md#lượt-trọng-tài-interviewjudge), đóng dấu lên lượt user lúc lưu lượt BA đáp nó (`BAChatService.SaveTurnAsync`, cùng chỗ và cùng luật chạy lại với `OffTopic`). Phải lưu vì phán quyết chỉ đúng ở lượt nó được đưa ra, mà suất xin file đích danh cần đọc lại nó ở mọi lượt sau. Chỉ có nghĩa khi đường xin file còn cửa (lúc khác trọng tài không được hỏi điều này và cờ là `false`). Mặc định `false`. Xem [requirement-flow.md](requirement-flow.md#lượt-xin-file-tất-định).
- `AgentConversation.ReadinessVerified` là **dấu đóng của cổng readiness**, và từ đó là **tín hiệu DUY NHẤT mở cổng "Write Requirement" trên UI** (`Index.cshtml` đọc cột này của lượt BA mới nhất; xem [requirement-flow.md](requirement-flow.md#cái-mở-cổng-là-một-cờ-không-phải-một-câu-chữ)): `true` ⇔ tại thời điểm lượt đó được lưu, model đã khai `ready` VÀ `RequirementReadinessGate.Evaluate` đã xét trên bản đồ bao phủ hiện hành và cho qua. Bước soạn tài liệu đọc cờ của lượt ĐANG ĐỨNG CUỐI để biết có được bỏ qua lần xét lại hay không — thay cho việc dò cụm "Write Requirement" trong transcript, thứ phụ thuộc vào chữ model sinh ra và bị mọi lượt ghi thêm phía sau xoá mất. Fail-closed: mặc định `false`, và chỉ MỘT đường được bật — lượt chat tự dựng cờ khi cổng vừa cho lời mời đi qua. Một đường ghi muốn giữ đường tắt phải chép cờ của lượt nó vừa đè lên thay vì tự dựng; hiện không đường nào làm thế (đường duy nhất từng chép là bước chốt mâu thuẫn, đã gỡ cùng cổng đó). Xem [requirement-flow.md](requirement-flow.md#cổng-chất-lượng-phía-yêu-cầu-đủ).
- `AgentConversation.DissentSuggestions` (lượt **assistant**, JSON mảng chuỗi, mã hóa at rest như `Suggestions`) là các chip trong `Suggestions` mang nhãn **bất đồng** (*"Tôi muốn khác"*, *"No, it works differently"*): bấm vào thì giao diện mở ô nhập tại chỗ thay vì gửi ngay. Nguồn là phán quyết `dissentChips` của [lượt trọng tài](requirement-flow.md#lượt-trọng-tài-interviewjudge), hoặc do cơ chế tự gắn khi chính nó soạn bộ chip (nhịp tóm tắt kiểm chứng). Null = không chip nào bất đồng (kể cả lượt cũ và lượt không qua trọng tài) ⇒ bấm là gửi ngay. Xem [requirement-flow.md](requirement-flow.md#lượt-hỏi-gộp-chuẩn-rõ-và-phanh-chống-hỏi-lại).
- `AgentConversation.OffTopic` đánh dấu một **cặp hỏi–đáp ngoài phạm vi** — câu hỏi không dính gì tới dự án (giá vàng, thời tiết…) và lượt BA từ chối nó. Đặt trên **cả hai** lượt của cặp, một lần lúc lưu lượt BA (`BAChatService.SaveTurnAsync`; lượt user nhận lại giá trị mỗi lần được chạy lại bằng "✎ sửa"/"↻ thử lại"). Cờ do model khai (`BAChatReply.OffTopic`). Cặp này **trong suốt**: cổng "Write Requirement" (`WriteRequirementGate.Resolve`), `InviteTurnToHide`, `IsReadinessVerifiedLatestTurn` và mọi tầng đúc kết yêu cầu (`ConversationTurnRenderer.CarriesNoRequirement`) đọc hội thoại như thể nó không có. Mặc định `false`. Xem [requirement-flow.md](requirement-flow.md#câu-ngoài-phạm-vi-cặp-hỏiđáp-trong-suốt).
- `Project.PermissionMatrix` (JSON `PermissionMatrixRow[]`) là **bảng phân quyền của ứng dụng**: mỗi dòng là một **tác vụ** của bản thiết kế UX, khóa theo `TaskId` (`T-NN`; cột `Screen`/`Function` chỉ để hiển thị, lấy lại từ bản thiết kế), × vai trò, mỗi ô mang **phạm vi dữ liệu** (`của mình` / `của đơn vị` / `tất cả`, rỗng = không có quyền). BA soạn nó NGẦM từ hội thoại (`PermissionMatrixDraftService`) ở bước "Write Requirement", ngay sau lượt thiết kế UX (`DesignPreparationService`); tác vụ mới lộ ra ở lần bấm sau được bổ sung dòng, thiết kế lại thì `PermissionMatrixBuilder.Rebind` làm tươi cột hiển thị; người dùng không rà nó trong chat mà xem/sửa ở popup mở từ nút «Xem bảng phân quyền» dưới khung Tiến độ khai thác (`GetPermissionMatrixQuery` đọc, `ConfirmPermissionMatrixUseCase` lưu). Phân quyền KHÔNG là một nhóm của bản đồ bao phủ; bảng này là đường duy nhất đưa phân quyền tới POC ở dạng máy đọc được — xem [requirement-flow.md](requirement-flow.md#bảng-phân-quyền-ba-tự-soạn-người-dùng-sửa-ở-popup).
- `Project.PermissionMatrixRemovedRoles` (JSON `string[]`, null = chưa xoá vai nào): các vai người dùng đã xoá hoặc đổi tên khỏi bảng phân quyền ở popup, để lượt bổ sung cột cho vai mới không thêm chúng trở lại (`PermissionMatrixGate.MissingRoles`).
- `Project.FlowMap`, `UxBlueprint`, `ReportMap` và `PermissionMatrix` là **bốn bảng BA tự soạn** — không bảng nào bày ra trong chat cho người dùng chốt. Chúng chỉ nằm trên `Project`, không có bản sao theo lượt trên `AgentConversation` (cột `AgentConversation.FlowMap` của thời bảng luồng còn là bảng chốt đã gỡ). Xem [requirement-flow.md](requirement-flow.md#các-bảng-của-buổi-phỏng-vấn-ba-tự-soạn-cả-bốn). Không có cột bảng đối tượng nghiệp vụ: trường dữ liệu của từng đối tượng sống TRONG `UxBlueprint` (`UxObject.Fields`), BA soạn ngầm ở "Write Requirement", xem [requirement-flow.md](requirement-flow.md#không-có-bảng-đối-tượng-nghiệp-vụ).
  - `FlowMap` (JSON `FlowMapRow[]`): luồng nghiệp vụ theo vai trò, luồng chính + ngoại lệ, mỗi luồng là chuỗi bước `{actor, action, outcome}`. BA ráp nó ở bước "Write Requirement" (`FlowMapDraftService`, trước lượt thiết kế UX) và ráp lại khi hội thoại có lượt mới (`FlowMapDraftedTurnCount`); người dùng đọc nó qua mục «Luồng sử dụng điển hình» của Product Brief. Ghi qua `FlowMapBuilder.Serialize` — tiếng Việt lưu nguyên chữ, không escape `\uXXXX`; bản cũ có escape vẫn đọc được. Bước cũ mang `"included": false` (thời bảng còn cho người dùng bỏ tích) bị `FlowMapBuilder.Parse` lọc lúc đọc. Agent không đọc cột thô mà đọc khối văn bản do `FlowMapBuilder.RenderBlock` dựng. Xem [requirement-flow.md](requirement-flow.md#bảng-luồng-ba-ráp-ở-write-requirement-người-dùng-đọc-nó-trong-product-brief).
  - `UxBlueprint` (JSON `UxBlueprint`): **bản thiết kế UX** của ứng dụng — `Objects` (đối tượng + vòng đời + `Fields` — trường dữ liệu có kiểu, bắt buộc, ràng buộc, câu báo lỗi, cờ `EditedByUser` cho trường người dùng đã sửa ở popup «Xem bảng dữ liệu»; `FieldCount` = số ô nhập tính từ `Fields`; `DesignedFieldCount` = số ô nhập lúc màn được xếp; `RemovedFields` = tên trường người dùng đã xoá, để lượt soạn sau không đề xuất lại), `Tasks` (danh mục tác vụ, ID `T-NN` ổn định, không bao giờ dùng lại nhờ `LastTaskNumber`/`LastScreenNumber`; mỗi tác vụ có `FlowSteps` = chữ của các bước luồng nó phục vụ và cờ `Placed`), `Screens` (màn theo pattern library + `Actions` đặt hành động: `Placement`/`Prominence`/`WhenState`/`Form`), `Navigation` (menu + trang đích theo vai), `DesignNotes` (góp ý thiết kế từ POC Review), và ba trường do code tính: `Journeys`, `Metrics`, `Findings`. BA dựng danh mục, agent UiUx tổ chức màn hình (`UxDesignService`); người dùng không rà nó (xem ở popup chỉ đọc, góp ý ở POC Review). **NGOẠI LỆ của khuôn "null = chưa chốt"** ở khối này: nó là nguồn phạm vi DUY NHẤT của dự án nên chở cả tác vụ chưa xếp chỗ (`Placed = false`, do lượt chắt lọc thêm) — "đã thiết kế" phải hỏi `UxBlueprintBuilder.IsDesigned`, "còn việc chờ" hỏi `HasPending`. Tên màn (`UxScreen.Name`) và tên đối tượng/trạng thái viết bằng **tiếng Anh** (nhãn của bản demo), còn lại giữ ngôn ngữ nghiệp vụ: [luật đặt tên màn hình](requirement-flow.md#tên-màn-hình-là-nhãn-menu-của-bản-demo-nên-nó-ngắn-và-bằng-tiếng-anh). Xem [requirement-flow.md](requirement-flow.md#bản-thiết-kế-ux-ba-dựng-danh-mục-tác-vụ-uiux-tổ-chức-màn-hình).
  - `ReportMap` (JSON `ReportMapRow[]`): **bảng báo cáo / thống kê** — mỗi báo cáo một dòng: `Report` (tên, đọc được như một màn hình và theo [luật đặt tên màn hình](requirement-flow.md#tên-màn-hình-là-nhãn-menu-của-bản-demo-nên-nó-ngắn-và-bằng-tiếng-anh): tiếng Anh, 2–4 từ), `Question` (báo cáo đó trả lời câu hỏi gì, bằng lời người dùng), `Source` (lấy số từ bản ghi nào — chữ tự do, BA ráp theo hội thoại), `Breakdown` (gộp/lọc theo gì), `FilteredList` / `OwnScreen` (hai cờ xếp chỗ model khai), `Screen` (màn hình báo cáo đứng trên — màn tổng quan chung hoặc màn riêng, code gán; rỗng = dòng cũ, mỗi báo cáo một màn), `Included`. **Người dùng không rà bảng này**: `ReportMapDraftService` ráp nó ngầm khi nhóm «Báo cáo / thống kê» vừa `[RÕ]`; lượt thiết kế UX gieo mỗi báo cáo thành một **tác vụ báo cáo** (`UxInventoryBuilder.ReportTasks`, tất định) đặt đúng chỗ `Screen` ghi — đó là lý do bảng này phải có mặt TRƯỚC bản thiết kế và bảng phân quyền, và **không có trường "ai xem"**: quyền xem của một báo cáo được chốt ở bảng phân quyền như mọi tác vụ khác. `Included=false` chỉ còn ở dữ liệu dự án cũ; lượt ráp luôn ra `true`. Không có `Locked`/`Evidence`. Xem [requirement-flow.md](requirement-flow.md#bảng-báo-cáo-gom-về-một-màn-hình-tổng-quan).
  - Không có cột bảng thông báo / danh sách người nhận — người nhận email không chốt ở buổi phỏng vấn. Xem [requirement-flow.md](requirement-flow.md#nhóm-thông-báo-không-chốt-ở-buổi-phỏng-vấn).
  - `PermissionMatrix` theo luật KHẮT KHE MỘT CHIỀU (nhóm của nó KHÔNG BAO GIỜ `[RÕ]` khi chưa có bảng, vì nó không được hỏi bằng câu hỏi); `FlowMap`, `UxBlueprint` và `ReportMap` thì chỉ **ráp lại / thiết kế từ** thứ hội thoại đã trả lời — và `FlowMap` không được làm bằng chứng cho bản đồ (nó được ráp TỪ bản đồ). Áp luật một chiều cho chúng là dựng một vòng khóa kín — cổng đòi nhóm `[RÕ]`, bản đồ đòi có bảng. Với `ReportMap` điều đó còn là điều kiện MỞ CỔNG: bảng chỉ được ráp khi nhóm «Báo cáo / thống kê» đã `[RÕ]`.
- `PocComments` giữ **cả** ghi chú Brief lẫn ghi chú POC (`Target`) vì chúng là cùng một dòng lịch sử: người yêu cầu chê bản mô tả hay chê bản demo thì đều là "điểm chưa đạt của phiên bản Brief thứ n". Ghi chú Brief trước đây chỉ tan vào transcript nên sau khi Brief lên bản mới là không truy lại được. Bảng thứ hai bị loại vì sẽ trùng gần hết cột với bảng này, mà pin trên bản demo vẫn phải đọc bảng cũ.
- `PocComment.BriefVersion` đóng dấu bản Brief mà ghi chú nói VỀ, theo hai quy tắc khác nhau có chủ ý: ghi chú POC lấy bản **đã duyệt** hiện hành (POC dựng từ chính nó), còn ghi chú Brief đóng dấu `draft` rồi được `ApproveRequirementUseCase` **nâng lên `V{n}` cùng lúc với file draft**. Đoán trước số version lúc ghim là gán ghi chú cho một bản có thể không bao giờ tồn tại (bản draft bị bỏ).
- `PocComment.Route` tách khỏi `Status`: trạng thái cũ `RoutedToRequirement` vừa là vòng đời vừa là đường đi, nên ghi chú đi đường tài liệu không bao giờ có được trạng thái "đã sửa xong". Giá trị enum cũ **giữ nguyên** (đã nằm trong DB dạng chuỗi).
- **Thu hồi ghi chú có hai hệ quả, chia theo "đã từng gửi đi chưa"** (`WithdrawPocCommentUseCase.WasDispatched` — không `Route`, không `RevisionTaskId`, không `AddressedAtUtc`). Nút Delete chỉ áp dụng cho ghi chú POC còn `Open` hoặc `Deferred` (`PocNoteDisplayStatus.IsWithdrawable`; ghi chú hoãn đã có `Route` nên luôn là thu hồi mềm); trong đó ghi chú **chưa từng gửi đi** bị **xoá thật** (gõ nhầm/gõ thử: chưa ai ngoài người gõ nhìn thấy nó, để lại một dòng gạch ngang chỉ làm loãng lịch sử), còn ghi chú **đã đi một vòng rồi được mở lại** ("vẫn chưa đạt" giữ `RevisionTaskId`) chỉ được đóng dấu `WithdrawnAtUtc` — vòng sửa đã chạy theo nó, xoá đi là làm bàn giao của agent nói về một ghi chú không còn tồn tại. Trần 300 ghi chú/dự án đếm theo dòng **chưa thu hồi**.
- **Xoá thật một ghi chú phải lùi con trỏ `Project.PocFeedbackHarvestedCount`** khi dòng bị xoá nằm trước con trỏ: con trỏ là một `Skip()` đếm theo số lượng trên tập ghi chú POC xếp theo `(CreatedAt, Id)`, tập ngắn lại mà con trỏ đứng yên thì lượt harvest sau nhảy qua đúng một ghi chú mới (xem [requirement-flow.md](requirement-flow.md#vòng-học-chạy-ở-cổng-duyệt)).


## Workflow schema

```mermaid
erDiagram
    WorkflowRun {
        Guid Id PK
        Guid ProjectId FK
        WorkflowRunKind Kind
        string Name
        WorkflowRunStatus Status
        WorkflowStageKey CurrentStage
        DateTime CreatedAt
        DateTime StartedAt
        DateTime FinishedAt
    }

    AgentTask {
        Guid Id PK
        Guid WorkflowRunId FK
        Guid ProjectId FK
        Guid AgentId FK "optional"
        AgentTaskType Type
        AgentTaskStatus Status
        string Title
        string Input
        string RevisionFeedback
        string Output
        string Error
        int Attempt
        DateTime CreatedAt
        DateTime StartedAt
        DateTime FinishedAt
    }

    Project ||--o{ WorkflowRun : WorkflowRuns
    WorkflowRun ||--o{ AgentTask : AgentTasks
    Project ||--o{ AgentTask : AgentTasks
    AgentTask ||--o| AgentRunCheckpoint : checkpoint
    Agent ||--o{ AgentTask : assigned
```

### Status model

```mermaid
stateDiagram-v2
    [*] --> Queued
    Queued --> Running
    Running --> Completed
    Running --> Failed
    Running --> Queued: startup recovery nếu app restart
```

`WorkflowRunStatus` có thêm `WaitingForHuman` để biểu diễn gate duyệt giữa các stage.

### Index quan trọng

| Entity | Index | Lý do |
|---|---|---|
| `WorkflowRun` | `(ProjectId, Status, CreatedAt)` | Query status theo project |
| `AgentTask` | `(ProjectId, Status, CreatedAt)` | Query task theo project/status |
| `AgentTask` | `(Status, CreatedAt)` | Worker poll task queued cũ nhất mỗi ~2 giây |

## AI config/runtime schema

```mermaid
erDiagram
    AiModel {
        Guid Id PK
        string ModelId
        string Endpoint
        string ApiKey_encrypted
        int ContextWindow
        decimal InputPricePerMillionTokens
        decimal CachedInputPricePerMillionTokens
        decimal OutputPricePerMillionTokens
        bool IsActive
        bool SupportsVision
        bool DisablePromptCache
        bool StickySessionRouting
        ReasoningEffortSetting ReasoningEffort
        string CreatedByUsername
        DateTime CreatedAt
    }

    Agent {
        Guid Id PK
        AgentRoleKey RoleKey UK
        string Description
        string Color
        Guid AiModelId FK
        string CreatedByUsername
        DateTime CreatedAt
    }

    ToolDefinition {
        Guid Id PK
        string Name
        string DisplayName
        string Description
        string ServiceType
        string MethodName
        bool IsActive
    }

    AgentTool {
        Guid AgentId PK, FK
        Guid ToolDefinitionId PK, FK
    }

    AgentModelCallLog {
        Guid Id PK
        Guid ProjectId FK
        Guid AgentId FK
        Guid WorkflowRunId "nullable, index only"
        string AgentName
        string ModelId
        string RequestJson
        string ResponseText
        string ErrorMessage
        int PromptTokens
        int CachedPromptTokens
        int CompletionTokens
        int TotalTokens
        long DurationMs
        long FirstByteMs "nullable"
        long MaxStreamGapMs "nullable"
        int HttpStatusCode
        bool IsSuccess
        int Step
        string Purpose
        DateTime CreatedAt
    }

    AiModel ||--o{ Agent : powers
    Agent ||--o{ AgentTool : has
    ToolDefinition ||--o{ AgentTool : is_assigned
    Project ||--o{ AgentModelCallLog : logs
    Agent ||--o{ AgentModelCallLog : logs
```

### Ghi chú thiết kế

- `AiModel.ApiKey` và `Project.GitAccessToken` được encrypt/decrypt bằng EF value converter. `IApiKeyProtector` phải là singleton vì EF cache model toàn cục.
- `AgentModelCallLog.WorkflowRunId` có index nhưng không khai FK để tránh multiple cascade path; truy vấn join thủ công khi cần.
- `AgentModelCallLog.Step` là **lượt gọi model thứ mấy trong một task agent**, do `ModelCallLoggingChatClient`
  đếm từ 1 theo instance. Đường agent (`AgentRunService`, purpose `AgentRun`) dùng chung một instance cho cả
  task nên thấy 1, 2, 3… — đọc cùng `MaxSteps` của bước pipeline để biết task có tiêu hết ngân sách bước không.
  Mọi lời gọi qua `LlmClient` (các purpose `BA*`, review POC) dựng đường ống mới mỗi lần nên **luôn bằng 1**;
  popup AI Call Logs vì thế chỉ hiện nhãn "Step" khi `Step > 1`.
- `AgentModelCallLog.FirstByteMs` / `MaxStreamGapMs` là nhịp stream của lời gọi streaming (ms tới dữ liệu đầu tiên,
  khoảng lặng dài nhất). Cả hai null = lời gọi không stream hoặc log cũ; chỉ `FirstByteMs` null = stream không nhận
  được byte nào. Ý nghĩa và cách đo: [llm-and-prompts.md](llm-and-prompts.md) (đoạn về `StreamTiming`).
- `AgentTool` là bảng many-to-many explicit với composite key.
- `ToolDefinition` unique theo `(ServiceType, MethodName)` để đồng bộ discovery không tạo trùng.
- `ToolDefinition.Description` để `nvarchar(max)`: nó là bản chép nguyên `[Description]` của tool trong
  code — prompt gửi cho LLM, chỉ dài thêm theo thời gian. Cột bound (từng là `nvarchar(3000)`) khiến
  `ToolDiscoveryService` ném `String or binary data would be truncated` **ngay lúc khởi động** khi có tool
  vượt trần. `ToolDefinitionColumnTests` chốt điều này ở CI.
- `Agent.RoleKey` là unique: mỗi role đúng một agent — mọi lookup agent trong hệ thống đều theo `RoleKey`.

## Security/RBAC/Audit schema

```mermaid
erDiagram
    AppUser {
        Guid Id PK
        string Username UK
        string DisplayName
        string OrgUnitName
        string UserMemory
        string Email
        bool NotifyInApp
        bool NotifyByEmail
        bool NotifyOnGate
        bool NotifyOnCompleted
        bool NotifyOnFailed
        DateTime CreatedAt
    }


    RolePermission {
        Guid Id PK
        string Role
        AppPermission Permission
    }

    AuditLog {
        Guid Id PK
        AuditCategory Category
        AuditAction Action
        string EntityId
        string Summary
        string ActorUsername
        string ActorRole
        string BeforeJson
        string AfterJson
        DateTime CreatedAt
    }

    SystemLog {
        long Id PK
        DateTime Timestamp
        SystemLogLevel Level
        string SourceContext
        string Message
        string Exception
        string RequestPath
        string Properties
    }
```

| Constraint/index | Ý nghĩa |
|---|---|
| `AppUser.Username` unique | Không trùng tài khoản đăng nhập |
| `RolePermission(Role, Permission)` unique | Một permission chỉ được cấp một lần cho role |
| `AuditLog.CreatedAt`, `(Category, CreatedAt)` | Lọc/sắp xếp audit log |
| `SystemLog.Timestamp`, `(Level, Timestamp)` | Sắp xếp + xoá theo hạn giữ; lọc theo mức ở tab System Logs (màn Logs) |

## Notifications và Feedback schema

```mermaid
erDiagram
    Notification {
        Guid Id PK
        string RecipientUsername
        NotificationType Type
        string Title
        string Message
        Guid ProjectId
        string ProjectName
        Guid WorkflowRunId
        string Link
        DateTime CreatedAt
        DateTime ReadAt
    }

    Feedback {
        Guid Id PK
        FeedbackType Type
        FeedbackStatus Status
        string Title
        string Message
        string CreatedByUsername
        string SubmittedByName
        DateTime CreatedAt
        DateTime UpdatedAt
    }

    FeedbackAttachment {
        Guid Id PK
        Guid FeedbackId FK
        FeedbackAttachmentKind Kind
        string FileName
        string ContentType
        long SizeBytes
        string StoredPath
        DateTime CreatedAt
    }

    Feedback ||--o{ FeedbackAttachment : Attachments
```

`Notification` index `(RecipientUsername, ReadAt, CreatedAt)` phục vụ chuông thông báo: đếm unread và lấy danh sách mới nhất.

## Prompt/eval schema

```mermaid
erDiagram
    PromptTemplateVersion {
        Guid Id PK
        string PromptKey
        int VersionNumber
        string Content
        string ChangeNote
        bool IsActive
        string CreatedByUsername
        DateTime CreatedAt
    }

    EvalScenario {
        Guid Id PK
        string Name
        string PromptKey
        string UserInput
        string Criteria
        bool IsActive
        string CreatedByUsername
        DateTime CreatedAt
        DateTime UpdatedAt
    }

    EvalRun {
        Guid Id PK
        string Note
        string PromptKey
        Guid TargetModelId "no fk"
        string TargetModelName
        Guid JudgeModelId "no fk"
        string JudgeModelName
        EvalRunStatus Status
        int ScenarioCount
        int CompletedCount
        double AverageScore
        long TotalTokens
        string Error
        string CreatedByUsername
        DateTime CreatedAt
        DateTime StartedAt
        DateTime FinishedAt
    }

    EvalResult {
        Guid Id PK
        Guid EvalRunId FK
        Guid EvalScenarioId "no fk"
        string ScenarioName
        string Output
        Guid PromptVersionId "no fk"
        int PromptVersionNumber
        int Score
        string JudgeReasoning
        bool IsSuccess
        string ErrorMessage
        int TargetTokens
        int JudgeTokens
        long DurationMs
        DateTime CreatedAt
    }

    EvalRun ||--o{ EvalResult : Results
```

### Index/constraint quan trọng

| Entity | Index | Lý do |
|---|---|---|
| `PromptTemplateVersion` | `(PromptKey, VersionNumber)` unique | Version history không trùng |
| `PromptTemplateVersion` | `(PromptKey, IsActive)` | Lấy bản active nhanh |
| `EvalScenario` | `(IsActive, CreatedAt)` | Lọc scenario active |
| `EvalRun` | `(Status, CreatedAt)` | Worker poll queued + UI list |
| `EvalResult` | `EvalRunId`, `EvalScenarioId` | Chi tiết run và so sánh scenario |

## OrgUnits + Associates — đồng bộ từ employee-api

```mermaid
erDiagram
    OrgUnit {
        Guid Id PK
        string OrgUnitCode
        string DisplayName
        string CostCenter
        string TargetResponsible
        string TrgtManagerLId
        string TypeOrganize
        bool IsDelete
    }

    Associate {
        Guid Id PK
        string PersonalNumber
        string GlobalId
        string UserId
        string DisplayName
        string OrgUnitCode
        string OrganizationUnit
        string Email
        string Gender
        string Position
        DateTime HiredDate
        DateTime LeavingDate
        bool IsDelete
    }
```

Không seed sẵn. Hai bảng được job Hangfire `OrganizationSyncJob` (`Services/Organization`) đồng bộ từ
employee-api mỗi ngày theo `EmployeeApi:SyncCron` (mặc định 11:00 giờ địa phương của máy chủ — cấu hình ở
[configuration.md](configuration.md); để rỗng là tắt đồng bộ). DB còn trống lúc khởi động thì job chạy ngay
một lần.

- **Thứ tự:** orgUnit (`OrgUnitsPath`) → nhân sự (`AllAssociatesPath`) → điền `LeavingDate`
  (`LeavingInfoPath`, mỗi người một lời gọi). Mỗi bước tự lưu; Hangfire thử lại cả job tối đa 3 lần.
- **Khớp bản ghi:** `OrgUnit` theo `OrgUnitCode` (API: `OrgUnitId`), `Associate` theo `PersonalNumber`.
  Bản ghi đang có giữ nguyên `Id`.
- **Xoá mềm:** không còn trong API ⇒ `IsDelete = true`; xuất hiện lại ⇒ bật lại (người quay lại thì xoá
  luôn `LeavingDate` cũ). Không xoá cứng vì `Project.OrgUnitCode` vẫn tra sang đơn vị cũ.
- **API trả danh sách rỗng ⇒ huỷ lần đồng bộ**, không xoá mềm cả bảng.
- **`LeavingDate`:** chỉ hỏi người đã bị xoá mềm mà chưa có ngày nghỉ; API chưa có thì hỏi lại lần sau.
  Một lời gọi lỗi không chặn người khác, nhưng **mọi** lời gọi đều lỗi thì job thất bại.
  `Gender` lưu dạng chuỗi (`"1"` nam, `"2"` nữ) từ số của API.
- **Department:** không có cột riêng — đơn vị có `TypeOrganize` là `A` hoặc `L` là department
  (`OrgChart.IsDepartmentType`, nơi duy nhất mang luật này).
- Cây orgUnit và bối cảnh BA cache 1 giờ ⇒ dữ liệu mới tới BA chậm nhất 1 giờ sau khi job xong.

Bảng của Hangfire (schema `HangFire`) nằm cùng DB nhưng do Hangfire tự tạo, không thuộc EF model — xem
[architecture.md](architecture.md#job-chạy-theo-lịch-đi-qua-hangfire).

Index chính:

- `OrgUnit.OrgUnitCode`
- `Associate.OrgUnitCode`
- `Associate.GlobalId`

## Cascade/delete behavior

| Relationship | Delete behavior | Lý do |
|---|---|---|
| `Project -> ProjectDocuments` | Cascade theo convention/relationship | Xóa project dọn tài liệu |
| `ProjectDocument -> ProjectDocumentRevisions` | Cascade | Xóa document dọn revision |
| `Project -> ProjectSourceFiles` | Cascade | Xóa project dọn source upload metadata |
| `Project -> WorkflowRuns` | Cascade | Xóa project dọn workflow |
| `WorkflowRun -> AgentTasks` | Cascade | Xóa run dọn task |
| `AgentTask -> AgentRunCheckpoint` | Cascade | Xóa task dọn checkpoint của lượt agent |
| `AgentTask -> Project` | Restrict | Tránh multiple cascade path |
| `AgentTask -> Agent` | SetNull | Xóa agent vẫn giữ task history |
| `AgentModelCallLog -> Project` | Cascade | Xóa project dọn call logs |
| `AgentModelCallLog -> Agent` | Restrict | Xóa agent không wipe audit lịch sử |
| `AgentConversation -> Project` | Cascade | Xóa project dọn chat |
| `AgentConversation -> Agent` | Restrict | Giữ lịch sử theo agent |
| `Agent -> AiModel` | Restrict | Không xóa model đang được agent dùng |
| `Feedback -> FeedbackAttachment` | Cascade | Xóa feedback dọn attachment metadata |
| `EvalRun -> EvalResult` | Cascade | Xóa run dọn result |
| `PocVariant -> Project` | Cascade | Xóa project dọn kết quả thử model |
| `PocVariant -> AiModel` | SetNull | Xóa model vẫn giữ kết quả đã đo (tên ở `ModelLabel`) — đó chính là thứ người ta đọc lại sau khi chọn model |

## Seed data

Khi DB khởi tạo rỗng, `DbInitializer` seed:

| Data | Nội dung |
|---|---|
| Role permissions | Chỉ role Admin (`HCP_IDEAAPP_API.ITA.ADMIN`): toàn bộ quyền (cấu hình được). Role IS4 khác không có dòng nào — Admin tự cấp |
| Tool definitions | Đồng bộ từ tool discovery |
| AI models | Một model mẫu `gpt-6-luna` @ `https://api.openai.com/v1`, ApiKey để trống (điền ở màn AI Models) |
| Agents | BA, Tech Lead, Developer, Tester, UI/UX |
| Agent tools | Tool mặc định theo role |

Không seed user nào: chế độ SSO tạo `AppUser` từ claim ở lần đăng nhập đầu; chế độ cục bộ tạo user mang nhãn ngắn của role ở `IdentityServer:LocalRole` (vd `ADMIN`) (xem [screens-and-permissions.md](screens-and-permissions.md#xác-thực--hai-chế-độ-không-có-mật-khẩu-trong-app)).
