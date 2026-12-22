# Màn hình, endpoint & bảo mật

## Các màn hình & endpoint

Route mặc định: `{controller=Projects}/{action=Index}/{id?}`. Mọi endpoint yêu cầu đăng nhập (fallback
policy) trừ nơi ghi `[AllowAnonymous]`. Quyền ghi ở cột phải; action ghi thêm quyền riêng nghĩa là
*chồng lên* quyền controller.

| Màn hình | Controller | Actions chính | Quyền |
|---|---|---|---|
| **Login** | `Account` | `GET Login` (AllowAnonymous — SSO thì Challenge sang IdentityServer, `LocalRole` có giá trị thì tự đăng nhập), `GET ReAuth`, `POST Logout`, `GET AccessDenied` | — |
| **Projects** (trang chủ) | `Projects` | `Index` (lọc theo chủ nếu không có `ProjectsViewAll`; cột `Status` hiện chặng của dự án — badge dùng chung `Shared/_ProjectStatusBadge`, xem [overview.md](overview.md#chặng-của-dự-án-projectstatus)), `POST Create`/`Update`/`Clone` (nhân bản dự án), `Mockup` (xem POC sandbox; `review=True` tiêm annotator), `PocReview` (review POC + ghim ghi chú; hộp thoại "Technical details" trên command bar — bốn tab chỉ `DeliveryAdvance`: vòng tự kiểm, đối chiếu spec, thiết kế màn hình (bản thiết kế UX chỉ đọc), lịch sử các vòng dựng kèm change log (ẩn khi chưa đủ hai vòng); tab cuối "Try another model" chỉ `PocModelExperiment`), `GET PocComments`, `POST AddPocComment`/`WithdrawPocComment`/`ReopenPocComment`, `GET PocShareLinks`/`SearchAssociates`, `POST CreatePocShareLink`/`RevokePocShareLink`, `POST TriagePocFeedback` (phân loại ghi chú cho hộp xác nhận), `POST DispatchPocFeedback` (gửi Dev chỉnh demo / gửi BA sửa tài liệu theo đúng tập con), `POST AcceptPoc`/`WithdrawPocAcceptance` (nghiệm thu bản demo và rút nghiệm thu — nghiệm thu KHOÁ chat BA + ghi chú POC, xem [workspace-and-poc.md](workspace-and-poc.md#nghiệm-thu-là-công-tắc-hai-chiều-và-nó-khoá-nội-dung)), `DownloadSource` (zip), `DownloadPocHandoff` (gói bàn giao POC: `kind=docx` đặc tả UI Word, `kind=html`, bỏ trống = zip — nút "UI spec"/"Hand-off package" trên command bar của POC Review khi bản demo có đặc tả màn hình) | `ProjectsView`; Create: `ProjectsCreate`; Clone: `ProjectsClone` (tách riêng để bật/tắt độc lập); thêm ghi chú POC: `ProjectsView` (như Feedback — quyền View đủ để gửi phản hồi của mình); thu hồi (chỉ ghi chú còn `Open`; chưa gửi đi ⇒ xoá thật, đã đi một vòng ⇒ đóng dấu `WithdrawnAtUtc`): chủ ghi chú hoặc `DeliveryAdvance`; nghiệm thu/rút nghiệm thu: `RequirementsManage` |
| **Requirements** (workspace chat BA) | `Requirements` | `Index`, `POST ChatStream` (SSE — đường chat chính, stream token), `POST Chat` (fallback postback), `GET ChatReplyStatus`, `POST UploadSource`/`DeleteSource`, `GET SourceContent`, `POST WriteRequirement`, `POST ConfirmColumnMap` (sửa bảng cột của file bảng tính — BA đã chốt và lưu ở lượt đọc file; endpoint chỉ lưu, không gửi tin nhắn), `GET PermissionMatrix` + `POST ConfirmPermissionMatrix` (popup xem/sửa bảng phân quyền mở từ nút «Xem bảng phân quyền» dưới khung Tiến độ khai thác — BA soạn ngầm bảng này ở bước "Write Requirement"; POST chỉ lưu, không gửi tin nhắn; nút, popup và cả hai endpoint đòi **thêm** `RequirementsPermissionMatrix` — thiếu quyền thì nút không render), không endpoint ghi nào cho bảng luồng, bản thiết kế UX hay bảng báo cáo (BA/UiUx soạn ngầm ở bước "Write Requirement"; người dùng đọc luồng ở Product Brief, góp ý thiết kế ở POC Review), `POST ReviseBrief`, `POST Approve`, `POST NewChat`, `POST RetryWorkflow`, `GET WorkflowStatus`/`WorkflowStream` (SSE), `GET DocumentRevisions`/`DocumentRevisionDiff`/`DocumentPreview`/`BriefVisual` (partial HTML của tab "Trực quan" trong popup Product Brief; 204 khi bản đó không có ảnh chụp)/`DownloadDocument` | `RequirementsView` (cũng là quyền hiện nút Requirements trên danh sách project — không có cờ hiển thị riêng); mọi thao tác ghi: `RequirementsManage`; popup bảng phân quyền: `RequirementsManage` **và** `RequirementsPermissionMatrix` (hai attribute xếp chồng; mặc định chỉ Admin có, role khác do Admin cấp ở popup Permissions). `ChatStream`/`NewChat`/`UploadSource`/`ReviseBrief`/`ChangeScreenPattern` (năm cửa ghi vào hội thoại BA, cùng đi qua `RequirementChatWriteGate`) **chỉ chủ project** gọi được — người vào bằng `ProjectsViewAll` chỉ đọc hội thoại dù có đủ mọi quyền (xem [phân quyền theo project](#phân-quyền-chiều-ngang--theo-project)); năm cửa đó còn bị khoá khi bản demo đã được nghiệm thu — xem [workspace-and-poc.md](workspace-and-poc.md#nghiệm-thu-là-công-tắc-hai-chiều-và-nó-khoá-nội-dung). |
| **Chia sẻ POC ra ngoài** | `PocShare` | `GET poc-share/{token}`, `GET {token}/demo`, `GET/POST {token}/comments` (chỉ góp ý của chính link; thêm vào bản nháp), `POST {token}/comments/send` (Send Note), `POST {token}/comments/{id}/delete` (xoá bản nháp chưa gửi) — **`[AllowAnonymous]`**, tách hẳn controller riêng để bề mặt ẩn danh không lẫn vào controller có quyền | — (bảo vệ bằng token + hạn dùng của `PocShareLinks`) |
| **Try another model** (tab trong hộp thoại "Technical details" trên POC Review) | `PocVariants` | `GET List` (bảng so sánh bản chính + biến thể, kèm danh sách model), `POST Start` (xếp hàng một biến thể dựng lại bản demo bằng model được chọn), `POST Delete` (xoá/huỷ biến thể chưa chạy hoặc đã xong), `GET Demo` (mở bản demo của biến thể — cùng `PocDemoResponse`/CSP sandbox với bản chính). Cơ chế ở [workspace-and-poc.md](workspace-and-poc.md#thử-model-khác-cho-developer-biến-thể-poc) | `ProjectsView` **và** `PocModelExperiment` (hai attribute xếp chồng ở cấp controller — mặc định chỉ Admin vì mỗi lượt tiêu token thật). Không cần `RequirementsManage`/`DeliveryAdvance`: thí nghiệm không đổi gì của dự án. Tab "Try another model" ẩn khi thiếu quyền |
| **Agent Dashboard** (điều phối delivery) | `AgentDashboard` | `Index`, `GET WorkflowStatus`/`ActiveAgents`/`AgentStats`/`AgentActivity`/`AgentCallLogs`/`CallLogDetail`/`CallLogImage`/`CallLogExport`/`CallLogTurnExport`/`DocumentPreview`, `POST ApproveStage`/`RejectStage`/`RequestRevision`/`RetryWorkflow`/`UpdateDeliveryConfig` | `AgentsView` (cũng là quyền hiện nút Agent Dashboard trên danh sách project — không có cờ hiển thị riêng); các POST cổng duyệt: `DeliveryAdvance` |
| **Agents** (cấu hình agent) | `Agents` | `Index` (panel vai chia hai tab **Prompts** / **Tools**, tab đang mở giữ ở hash `#tools` để lưu xong / đổi agent vẫn về đúng tab — chỉ ẩn/hiện trong cùng form `Update`; `?checklist=true` mở sẵn popup checklist), `Checklist(role)` (bật/tắt bài học của MỘT vai — mỗi bucket (chung / từng department) là một **tab**, bài học của bucket là một **bảng** có bộ lọc trạng thái (`checklist.js`; không JS thì các bucket xếp chồng), tab đang mở nhớ ở `sessionStorage` nên lưu xong popup mở lại đúng tab; nút nằm trong panel của vai đang chọn, chỉ hiện với vai có đường học: xem `LearnedChecklistRoles`; trên màn Agents nút mở **popup** nạp từ `ChecklistModal(role, agentId)`, trang riêng là đường lùi khi JS tắt), `POST Update` (model, tools...), `POST SaveChecklist(role, ..., deleteId, blockId, returnAgentId)` (một form mỗi bucket: tick bật/tắt + sửa chữ, `deleteId` xóa hẳn một mục — UI không còn nút xóa, chặn một mục không đang dùng — đang chờ/đang nghỉ/đã gộp — vào danh sách cấm; có `returnAgentId` ⇒ quay về Agents và mở lại popup) | `AgentsView` / `AgentsManage` |
| **AI Models** | `Models` | `Index` (kèm khối **Model theo vai trò** — [suất model dùng chung](llm-and-prompts.md#suất-model-dùng-chung-model-theo-vai-trò)), `POST Create`/`Update`/`Delete`/`TestConnection`/`TestPromptCache`/`UpdateSlot` | `ModelsView` / `ModelsCreate`/`Edit`/`Delete`; `TestConnection` và `TestPromptCache` cần `ModelsCreate` HOẶC `ModelsEdit`; `UpdateSlot` cần `ModelsEdit` (thiếu quyền thì dropdown của khối chỉ để xem) |
| **Usage** (chi phí LLM) | `Usage` | `Index(year?)` — theo model/project/tháng + roll-up phòng ban | `UsageView` |
| **Delivery Quality** | `Quality` | `Index(year?)` — độ tin cậy model, phễu khai thác yêu cầu, bảng theo project | `QualityView` |
| **Prompt Evals** | `Evals` | `Index(runPromptKey?, runStatus?, page, pageSize)`, `POST CreateScenario`/`UpdateScenario`/`DeleteScenario`/`StartRun`/`CancelRun`/`DeleteRun`, `GET RunStatus`/`RunDetail`/`Compare`; kiểm toán trọng tài: `GET JudgeAudits`/`JudgeAudit(id)`, `POST StartJudgeAudit`/`CancelJudgeAudit` | `EvalView` / `EvalManage`; kiểm toán trọng tài cần **thêm** `ProjectsViewAll` (trang hiện lại trích hội thoại của mọi project) |
| **Prompt Studio** (danh sách prompt nằm ở tab **Prompts** của màn Agents) | `Prompts` | `Detail`, `Diff`, `Download`, `PocGallery`, `POST Save`/`Activate`/`RevertToFile` | `AgentsView` / `AgentsManage` (POST) — Prompt Studio đã gộp vào màn Agents, không có quyền riêng |
| **Feedback** | `Feedback` | `Index`, `POST Submit` (kèm files), `POST UpdateStatus` (triage), `GET Attachment`, `POST Delete` | `FeedbackView` / `FeedbackManage` |
| **Notifications** | `Notifications` | `Index`, `GET Feed` (chuông poll), `GET Open` (đánh dấu đọc + đi tới link), `POST MarkAllRead`, `GET/POST Preferences` | chỉ cần đăng nhập (dữ liệu tự lọc theo username) |
| **Settings** | `Settings` | `Index`, `POST Update` — sửa `Commands:Allowed`, `AgentWorkspace:AllowedFileExtensions`, trần ngân sách LLM (`Budget`)... ghi ngược vào appsettings qua `AppSettingsFileStore`; `POST TestEnvironment` — nút **Test Environment**, trả JSON bảng kiểm tra môi trường ([operations.md](operations.md#kiểm-tra-môi-trường-triển-khai-nút-test-environment)) | `SettingsView` / `SettingsManage` (cả `Update` lẫn `TestEnvironment`) |
| **User Roles** (gán vai trò trên IdentityServer) — bảng role IS4 (`Roles`) nạp khi vào trang; bấm một role mở popup người dùng của role đó (`UsersByRole`), trong popup tìm user LDAP để gán (`Assign`) và xóa từng hàng (`Withdraw`, qua hộp xác nhận `#urRemoveConfirmModal` — không dùng `confirm()` của trình duyệt) | `UserRoles` | `Index` (vào được khi có `UserRolesView` **hoặc** `AdministrationManageRoles`), `Roles`, `SearchUsers`, `UsersByRole` (`UserRolesView`), `POST Assign`/`Withdraw` (`UserRolesManage`) — gọi REST API của IS4, **chỉ chạy ở chế độ SSO (`IdentityServer:LocalRole` trống)** | `UserRolesView` / `UserRolesManage` |
| **Permissions** (ma trận quyền) — popup mở bằng nút chính **Permissions** trên command bar của User Roles, không còn mục menu riêng | `Roles` | `Index` (chỉ chuyển hướng tới `/UserRoles#permissions` cho link cũ), `POST Update(roles, granted)` (lưu ma trận rồi quay về User Roles — chỉ thay quyền của các role đang hiện trên popup). Ma trận do `UserRolesController.Index` nạp sẵn qua `GetRolePermissionMatrixQuery` khi người dùng có quyền; không có thì nút Permissions bị ẩn. **Cột = danh sách role IS4** (cùng nguồn `RolesByAPIName` với bảng role của trang) — xem [ma trận theo role IS4](#ma-trận-quyền-theo-role-identityserver) | `AdministrationManageRoles` (mặc định chỉ Admin) |
| **Logs** — một mục menu, hai tab là link đổi trang (`Views/Logs/_LogsTabs`), tab thiếu quyền bị ẩn | `Logs` | `Index` (chỉ chuyển hướng tới tab đầu tiên được xem: Audit Log, không có thì System Logs) | `AuditView` **hoặc** `SystemLogView` (cổng cấp controller nhận một trong hai) |
| ↳ tab **Audit Log** | `Logs` | `Audit(category?, page, pageSize)` — nhật ký thay đổi cấu hình, lọc theo category | `AuditView` (attribute riêng trên action) |
| ↳ tab **System Logs** | `Logs` | `SystemLogs(level?, q?, page, pageSize)` — log Warning/Error đã chép vào DB, lọc theo mức tối thiểu + tìm phía server trong message/logger/exception/URL, popup chi tiết có nút Copy. Cơ chế ở [operations.md](operations.md#log-warningerror-trong-db-màn-system-logs) | `SystemLogView` (mặc định Admin + TeamDev; quyền riêng vì exception lộ đường dẫn máy chủ, tên bảng, trích dữ liệu) |
| **Hangfire Dashboard** (job theo lịch — đồng bộ dữ liệu tổ chức) | *(middleware Hangfire, không phải controller)* | `/hangfire` — xem lịch `organization-sync`, lịch sử chạy, lỗi; bấm chạy ngay / xoá job. Cơ chế ở [architecture.md](architecture.md#job-chạy-theo-lịch-đi-qua-hangfire) | **Chỉ Admin** (`HangfireDashboardAuthorizationFilter` kiểm role, không qua bảng quyền). Chưa đăng nhập ⇒ về trang Login; vai trò khác ⇒ 403 |
| — | `Home` | `Error` (AllowAnonymous) | — |
| **Debug MCP** (cho Claude Code, không phải màn hình) | *(endpoint MCP `Mcp/DebugMcpTools`, không phải controller)* | `/mcp/debug` — tool chỉ đọc dữ liệu mọi dự án. **Tắt mặc định**, chỉ map khi `DebugMcp:Enabled` + token đủ dài. Cơ chế ở [operations.md](operations.md#debug-bằng-claude-code-qua-mcp-endpoint-chỉ-đọc) | `AllowAnonymous` với cookie/SSO; chặn bằng **bearer token** `DebugMcp:Token` (`DebugMcpTokenMiddleware`, trước `UseAuthentication`) — không qua bảng quyền |

---

## Bảo mật: đăng nhập, phân quyền, rào chắn

### Xác thực — hai chế độ, không có mật khẩu trong app

App **không tự quản mật khẩu**: bảng `AppUser` không có cột `PasswordHash`, và không có form
username/password. Đăng nhập rẽ theo **`IdentityServer:LocalRole`** (đổi **không cần build lại**):

| `LocalRole` | Hành vi |
|---|---|
| Có giá trị = **tên role IS4 đầy đủ** (repo này và repo team mặc định `HCP_IDEAAPP_API.ITA.ADMIN`) | Cục bộ: `GET /Account/Login` **tự phát cookie** cho user mang **nhãn ngắn** của role (`RoleNames.ShortLabel`, vd `HCP_IDEAAPP_API.ITA.DEV` ⇒ `DEV`; tra không phân biệt hoa/thường, chưa có thì tự tạo qua `SsoUserProvisioner` như luồng SSO — DB không seed user nào) và phát claim Role là **chính role đó** (đã chuẩn hoá) — cùng dạng với phiên SSO, nên role IS4 nào có trong ma trận cũng thử cục bộ được. Giá trị không có dấu chấm (gõ sai, hay giá trị cũ `Admin`/`TeamDev`/`User`) ⇒ app dừng lúc khởi động (`IdentityServerSettings.EnsureValid`) thay vì phát một role không có quyền gì. Dành cho dev/nội bộ. Không có IdP nên **config là nguồn duy nhất của vai trò** ở chế độ này; Admin có toàn bộ quyền từ seed (DB mới) và không tự khóa được ma trận quyền. Nút Logout bị ẩn. Mỗi lần khởi động log `Warning` để máy triển khai không lỡ giữ giá trị dev |
| Trống `""` / thiếu key | SSO: challenge sang OpenID Connect của Bosch. Sau khi IdP xác thực, `SsoUserProvisioner` tra user theo claim `username` (≈ NTID) và đồng bộ đơn vị tổ chức từ claim `department` vào `AppUser.OrgUnitName`. **Vai trò không đi qua DB**: mỗi role claim của IdP thành một claim `ClaimTypes.Role` của phiên, giữ **nguyên tên role IS4** (chỉ chuẩn hoá trim + viết HOA — `RoleNames.Normalize`), không ánh xạ qua enum nào ⇒ role mới tạo bên IS4 dùng được ngay |

Rào chắn chung của tầng web:

- Cookie auth: `LoginPath=/Account/Login`, hết hạn 8h **sliding**, `HttpOnly`, `SameSite=Lax`,
  `Secure=Always` (Development thì `SameAsRequest` để chạy HTTP local).
- **Fallback authorization policy**: *mọi* endpoint đòi đăng nhập trừ khi gắn `[AllowAnonymous]` —
  controller mới quên `[Authorize]` vẫn an toàn. Quan trọng vì trang Settings sửa được `Commands:Allowed`.
- **Antiforgery tự động**: `AutoValidateAntiforgeryTokenAttribute` global — mọi POST đều được
  CSRF-protect kể cả khi quên attribute.
- Security headers trên mọi response: `X-Content-Type-Options: nosniff`, `X-Frame-Options: SAMEORIGIN`,
  `Referrer-Policy: no-referrer`. Không đặt CSP global (inline script hiện có); HTML do LLM sinh được
  sandbox ở endpoint riêng — `Projects/Mockup` (có đăng nhập) và `poc-share/{token}/demo` (khách). Cả hai
  đi qua **`Controllers/PocDemoResponse`**: header CSP `sandbox` (cố ý KHÔNG có `allow-same-origin`) chỉ
  được viết ở đúng một chỗ, nên siết rào là siết cho cả hai đường cùng lúc. Trang HTML người dùng upload làm
  tài liệu nguồn (mockup) cũng là HTML không tin cậy trên origin của app: `Requirements/SourceContent` gắn
  **cùng hằng số** `PocDemoResponse.SandboxCsp` khi mở bản gốc của nó — thiếu thì script trong file chạy với
  phiên đăng nhập của người xem (stored XSS).

### Phân quyền chiều DỌC — role × quyền mức hành động

- **Role = tên role của API resource trên IdentityServer** (vd `HCP_IDEAAPP_API.ITA.ADMIN`), dạng chuẩn hoá
  `RoleNames.Normalize` (trim + viết HOA) dùng chung cho claim của phiên, cột `RolePermission.Role` và cột của
  ma trận — *khác hẳn* `AgentRoleKey` (vai của AI). Không có enum role nào trong code: role cố định duy nhất là
  hằng `RoleNames.Admin` (giữ ô khóa, được seed toàn quyền, vào được Hangfire dashboard).
- **Vai trò KHÔNG được lưu ở DB** — không bảng, không cột. Chúng chỉ tồn tại trong claim của phiên đăng
  nhập, dựng lại từ đầu ở mỗi lần đăng nhập. Hệ quả phải nhớ: **không truy vấn được "ai đang giữ vai trò
  X"** cho người đang offline, nên mọi thứ cần biết vai trò của người vắng mặt phải dùng tiêu chí khác
  (xem `NotificationService`).
- **Một người giữ nhiều role** (mỗi vai trò phát một claim `ClaimTypes.Role`); quyền hiệu lực = **HỢP
  quyền** của tất cả vai trò, vì quyền giữa các vai trò *giao nhau* chứ không lồng nhau — **không được**
  rút gọn về vai trò "cao nhất". Role chưa có dòng nào trong ma trận đơn giản không cấp gì. Đăng nhập SSO
  mà IdP không phát role claim nào ⇒ phiên **không có quyền gì** (không còn rơi về vai trò mặc định) kèm một
  **log cảnh báo**, để người vận hành biết vì sao user đụng AccessDenied.
- Quyền mức hành động: enum `AppPermission` (30 quyền — xem cột "Quyền" ở bảng trên). `PermissionCatalog`
  (`Domain/Security`) gom quyền theo màn hình để render ma trận + lọc menu sidebar.
- **Một nguồn sự thật**: `IPermissionService` (cache MemoryCache; **mọi role cấu hình được** —
  không có role toàn quyền ngầm định. Chống tự khóa: Admin **luôn** có `AdministrationManageRoles`
  (`PermissionService.AdminLockedPermission`) dù DB không có dòng, popup hiện ô đó dạng khóa),
  dùng bởi filter `[RequirePermission(...)]` và `_Layout.cshtml`. Truyền nhiều quyền
  (`[RequirePermission(A, B)]`) = **cần một trong số đó** (OR); muốn buộc đủ cả thì xếp nhiều attribute (AND).
- Cấu hình runtime ở popup **Permissions** của trang User Roles; lưu xong `InvalidateCache()` ⇒ **hiệu lực ngay, không cần đăng nhập lại**.
- Ma trận có **một nhóm User Roles** gồm ba dòng: `UserRolesView` (Read), `UserRolesManage` (gán/thu hồi role
  trên IS4) và `AdministrationManageRoles` (sửa chính ma trận quyền — ô khóa của Admin). Chung nhóm vì cùng
  một trang, nhưng **cố ý giữ ba quyền riêng**: gán user ghi ra IdentityServer, còn ma trận ghi DB của app và
  vẫn chạy ở chế độ `LocalRole` (không có IS4).
- Tương tự, **nhóm Logs** gồm hai dòng `AuditView` (tab Audit Log) và `SystemLogView` (tab System Logs): chung
  nhóm vì cùng một màn, nhưng giữ hai quyền riêng vì exception trong System Logs có thể lộ đường dẫn máy chủ.
  Thiếu quyền ⇒ `/Account/AccessDenied`.
- **Thêm quyền mới**: thêm giá trị `AppPermission` → khai báo vào `PermissionCatalog.Screens` → gắn
  `[RequirePermission]` → (nếu là menu) thêm nhánh `@if` trong `_Layout.cshtml` → seed `DbInitializer` tự
  cấp cho Admin (seed toàn bộ catalog). Seed chỉ chạy khi `RolePermissions` còn trống, nên quyền mới muốn Admin của hệ
  thống ĐANG CHẠY có ngay thì migration phải tự chèn dòng `('HCP_IDEAAPP_API.ITA.ADMIN', <quyền>)` khi bảng đã có
  dữ liệu (`migrationBuilder.Sql` với `IF EXISTS (SELECT 1 FROM RolePermissions)`; quyền tách ra từ một quyền cũ thì
  cấp bù cho MỌI role đang có quyền cũ để giữ nguyên hành vi).

### Ma trận quyền theo role IdentityServer

Popup **Permissions** không có danh sách role cứng. Mỗi lần mở trang (người có
`AdministrationManageRoles`), `SyncRolePermissionsWithIdentityServerUseCase` gọi
`IdentityServerService.GetAllRolesAsync` (cùng endpoint `RolesByAPIName` với bảng role của trang), rồi
`GetRolePermissionMatrixQuery` lấy mỗi role IS4 làm một cột — tạo role mới bên IS4 rồi mở lại trang là cấu hình
quyền được ngay. Tiêu đề cột là nhãn ngắn (`RoleNames.ShortLabel`: đoạn sau dấu chấm cuối), tên đầy đủ ở tooltip.
Cột **Admin** (`RoleNames.Admin`) luôn có vì giữ ô khóa.

**Role đã mất bên IS4 bị xoá quyền khỏi DB** ngay trong lượt đó (ghi audit `Role/Delete` kèm danh sách quyền
đã xoá) — để quyền mồ côi không tự rơi vào tay người giữ một role IS4 tạo lại trùng tên sau này. Chốt chặn:
chỉ xoá khi danh sách IS4 lấy được và **không rỗng** (`GetAllRolesAsync` trả rỗng cả khi IS4 trả mã lỗi — coi
rỗng là "không biết", nếu không một lần IS4 trục trặc sẽ xoá sạch ma trận), và **không bao giờ** xoá quyền của
role Admin.

IS4 lỗi / không với tới / phiên hết hạn / trả rỗng, hoặc đang ở chế độ cục bộ (bỏ qua lời gọi — không có
access_token, và BaseURL không với tới sẽ treo trang tới timeout) ⇒ không xoá gì, trang vẫn mở, popup lấy cột
từ các role đang có quyền trong DB + Admin và báo "Không lấy được danh sách role từ IdentityServer". Vì vậy form gửi kèm hidden `roles` (các cột đang hiện):
`UpdateRolePermissionsUseCase` **chỉ thay quyền của những role đó**, role vắng mặt trên popup giữ nguyên. Người
chỉ có `AdministrationManageRoles` (không có `UserRolesView`) vẫn được đọc *tên* role IS4 qua đường này — cần
để cấu hình — nhưng không chạm được người dùng của role.

### Phân quyền chiều NGANG — theo project

Phân quyền theo role trả lời "role này có được làm việc X không" và **không** trả lời được "user A có
được đụng project của user B không". Việc đó là của `IProjectAccessGuard` (`Services/Security`), khai
báo trên action bằng **`[RequireProjectAccess]`**:

```csharp
[RequireProjectAccess]                                          // đọc "projectId", từ chối bằng 404
[RequireProjectAccess(Denial = ProjectAccessDenial.JsonError)]  // endpoint fetch: { ok=false, error }
[RequireProjectAccess("id", ProjectResource.Document)]          // id là ProjectDocument
[RequireProjectAccess("vm.ProjectId")]                          // id nằm trong view model đã bind
```

Là **action filter** (không phải authorization filter) vì id cần lấy sau model binding. Người không có
`ProjectsViewAll` chỉ thao tác được project **mình tạo**; ai có `ProjectsViewAll` (TeamDev/Admin mặc
định) pass ngay, không tốn thêm query. Từ chối luôn trả về **giống hệt** trường hợp "không tồn tại"
(redirect về danh sách / 404) để không xác nhận sự tồn tại của tài nguyên với người ngoài — chặn truy
cập chéo bằng GUID đoán/lộ qua URL/log.

**Ngoại lệ — hội thoại BA chỉ chủ project ghi được.** `ProjectsViewAll` cho *vào* trang Requirements của
project bất kỳ, nhưng năm cửa ghi vào transcript (`ChatStream`, `UploadSource`, `ChangeScreenPattern`, `ReviseBrief`,
`NewChat`) còn đi qua `Application/Requirements/RequirementChatWriteGate` (chủ project trước, khoá nghiệm thu sau),
và nó hỏi `IProjectAccessGuard.IsProjectOwnerAsync` — hàm này **bỏ qua** mọi quyền, chỉ so
`Project.CreatedByUsername` với username. Người không phải chủ (kể cả Admin có toàn bộ catalog) thấy hội thoại ở
chế độ chỉ đọc: ô nhập, 📎, New Chat, nút sửa/thử lại và ghi chú trên Brief đều tắt. Project không chủ
(`CreatedByUsername` null) vì thế không ai chat được. Các thao tác khác của trang (Write Requirement, Approve,
bảng cột/phân quyền/luồng…) vẫn theo luật thường ở trên.

`ProjectAccessCoverageTests` **fail build** nếu một action nhận `projectId` mà quên khai báo — quên
guard không làm gãy gì cả nên không có chốt chặn này thì lỗ hổng không ai thấy. Action nào không diễn
tả được bằng attribute thì tự kiểm tra trong thân hàm và phải khai báo lý do ở danh sách `Exempt` của
test đó (hiện chỉ có `AgentDashboardController.DocumentPreview`).

> **Thêm endpoint theo project**: action mới nhận `projectId` (hoặc id tài nguyên con) phải gắn
> `[RequireProjectAccess]` — chọn `Denial` khớp thứ client đang chờ (404 mặc định / `RedirectToProjects`
> cho trang / `JsonError` cho endpoint fetch). Xem các action hiện có trong `RequirementsController` làm mẫu.

### Bảo vệ bí mật & dữ liệu

- `AiModel.ApiKey` và `Project.GitAccessToken` mã hóa AES trong DB (`AesApiKeyProtector`); khóa từ `Encryption__ApiKeyKey`
  (fail-fast nếu thiếu). Giá trị không có prefix mã hóa được passthrough (tiện seed/test).
- Bí mật chỉ nạp qua env/user-secrets: SMTP password, IdentityServer client secret, URL repo Bosch private.
- Git token của dự án là ô **chỉ-ghi** ở popup *Config delivery*: trang chỉ hiện "đã lưu", không bao giờ render
  giá trị; ô trống khi lưu = giữ nguyên, muốn xoá thì tích "Clear saved token". Nhân bản dự án **không** chép token.
- Endpoint MCP debug (`/mcp/debug`) trả hội thoại và call log **đã giải mã** cho người cầm `DebugMcp:Token`, nhưng
  không bao giờ trả Git token/URL kèm mật khẩu hay file bí mật trong workspace — xem
  [operations.md](operations.md#debug-bằng-claude-code-qua-mcp-endpoint-chỉ-đọc).
- Prompt BA **không chứa PII** của Associates — chỉ dữ liệu gộp, tên thật chỉ ở vai trò HoD/manager.
- `AuditLogger` ghi nhật ký thay đổi cấu hình (Settings/Roles/Agent/Model/Prompt) kèm actor + before/after JSON.
