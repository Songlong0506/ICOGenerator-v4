# Các tính năng vệ tinh

## Notifications
> ⚠️ **Đường GỬI đang tắt tạm thời** (`NotificationService.Enabled = false`): không dòng `Notifications` nào được ghi, không kênh ngoài nào được gọi. Lý do: cách chọn người nhận cũ lọc theo quyền `DeliveryAdvance`, mà quyền suy ra từ vai trò, còn vai trò nay chỉ tồn tại trong claim của phiên đăng nhập (xem [screens-and-permissions.md](screens-and-permissions.md#phân-quyền-chiều-dọc--role--quyền-mức-hành-động)) — người cần được báo thì đang offline, không có phiên nào để đọc. Lựa chọn còn lại là gửi cho mọi user, tức làm phiền cả người không có quyền duyệt cổng, nên tạm im. **Bật lại** = đổi hằng số đó thành `true` SAU KHI đã có tiêu chí chọn người nhận không phụ thuộc vai trò. Phần đọc/đánh dấu đã đọc và trang Preferences vẫn chạy bình thường.

Bộ máy bên dưới giữ nguyên, mô tả dưới đây là hành vi khi bật lại:

- **In-app (chuông)**: `NotificationService` ghi bảng `Notifications` tại các sự kiện workflow (cổng chờ duyệt / hoàn tất / thất bại); client poll `GET /Notifications/Feed`. **Tiêu đề** của một thông báo là `[Description]` của chính `NotificationType` (đọc qua `EnumDisplay.GetTitle`), không phải chuỗi truyền vào từng đường gửi — đổi chữ ở enum là đổi chữ người dùng đọc, còn bản ghi cũ giữ tiêu đề lúc chúng được tạo.
- **Kênh ngoài (Teams webhook, SMTP email, Bosch Email Server API)**: opt-in qua config, fail-open (lỗi gửi chỉ log warning, không gãy workflow). Kiến trúc plugin: hiện thực `INotificationChannel` mới + đăng ký DI là xong. `BoschEmailServerNotificationChannel` gửi qua Email Server API nội bộ (HTTP + header `ApiKey`, giống các app Bosch khác) — dùng khi hạ tầng chỉ mở API thay vì SMTP; kèm chốt an toàn `OnlySendToTesterEmail` lọc người nhận về danh sách tester cho môi trường non-prod.
- **Tùy chọn theo user**: `/Notifications/Preferences` — bật/tắt kênh, chọn loại sự kiện, email cá nhân.

## Budget guard
`IBudgetGuard` chặn **trước** mỗi lời gọi model khi tổng chi phí trong kỳ (`Monthly`/`Daily`) chạm trần hệ thống hoặc trần mỗi-project. Chi phí tính y hệt trang Usage (cùng `ModelPriceBook` + `LlmCost`, kể cả phần token đọc từ cache). Chỉ chính xác khi model khai báo đơn giá. Bản tổng chi phí được **cache 15 giây** (IMemoryCache) và query tổng đi qua index `AgentModelCallLogs(CreatedAt)` — một agent run 40 bước không còn quét bảng log 40 lần; đổi lại trần có thể bị vượt thêm đúng lượng chi tiêu của cửa sổ cache đó (chấp nhận được cho một chốt chặn đo theo kỳ).

Admin đặt trần ở mục **LLM Budget** của trang **Settings** (bật/tắt, kỳ, trần hệ thống, trần mỗi project — ghi ngược vào section `Budget` của appsettings, xem [configuration.md](configuration.md)). `BudgetPolicy` đăng ký **scoped** và dựng lại từ `IConfiguration` (nạp `reloadOnChange`) mỗi scope, nên trần mới áp ngay từ lời gọi kế tiếp, không cần restart. Form nhận trần dạng chuỗi và parse không phụ thuộc culture (`12.5` hay `12,5` đều được; số âm bị từ chối).

## Usage & Delivery Quality
- **Usage**: biểu đồ theo tháng có **nút chuyển Cost / Tokens** (một trục tung mỗi lúc — hai biểu đồ render sẵn, `usage.js` đổi cái hiển thị và tiêu đề "Monthly cost"/"Monthly tokens", nhớ lựa chọn trong `localStorage`; tiêu đề, số tổng năm và chú giải của thước đo đang ẩn chỉ tàng hình chứ vẫn giữ chỗ (`.mc-stack`, chú giải `visibility: hidden`) để chuyển thước đo không làm khung giật; số tổng năm ở tiêu đề cũng đổi theo — $ ở Cost, token ở Tokens. Cột **Cost một màu, không chú giải** (tooltip vẫn tách bốn vế chi phí); cột **Tokens** chia bốn phần bốn màu kèm chú giải, chia như popover Total Tokens: uncached = prompt − cached − cache write; tiêu đề kèm tổng của năm — năm đang chạy ghi "YTD:", năm cũ ghi "Total:" (không lặp số năm vì bộ chọn Year đã hiện), nhãn và số cùng một dòng; view bỏ các tháng trống ở đầu năm nhưng giữ tối thiểu 6 tháng; chú giải của Tokens đặt ngay trên vùng vẽ theo thứ tự trên → dưới của cột; tổng tiền và nhãn cột dùng màu chữ trung tính vì xanh lá là màu của vế Cache read) + một card có ba tab **By Model / By Department / By Project**. Ba bảng dựng từ cùng một lần quét `AgentModelCallLogs` nên render sẵn cả ba, tab chỉ đổi panel hiển thị (`usage.js`, nhớ tab đang chọn trong `localStorage` vì đổi Year là submit lại trang). Tooltip thước đo Cost tách **bốn vế chi phí** cache read / cache write / uncached input / output — cùng bốn phần với thanh Total Tokens, nhưng đo bằng $ (tách bằng `CostFor` nên bốn vế cộng đúng bằng Cost, ghi cache tính giá input). Tab By Department là **bảng cây ba cấp** Department → Org Unit → Project (`UsageTreeNode`, dựng ở `GetUsageOverviewQuery.BuildDepartmentTree`): gốc là department gần nhất chứa đơn vị của project (`OrgChart.FindDepartment`, số đã roll-up), cấp giữa là đơn vị project gắn trực tiếp — đơn vị lồng nhiều tầng vẫn đứng ngay dưới department, project gắn thẳng department đứng ngay dưới department; đơn vị không dẫn tới department nào tự làm gốc, nhóm chưa gắn đơn vị luôn đứng cuối. Dòng cha luôn bằng tổng các con. Dòng con render sẵn với `[hidden]`, `usage.js` mở/đóng; bộ phân trang chỉ đếm dòng gốc (`data-pager-child` ở `site.js`) nên một trang không cắt ngang nhánh đang mở. Các bảng không có cột Calls (số lời gọi chỉ còn trong tooltip biểu đồ theo tháng). Bảng By Model: **mỗi dòng là một cặp (model, endpoint)** — cùng ModelId gọi qua hai endpoint là hai dòng, mỗi dòng tính theo đơn giá của chính endpoint đó (`AgentModelCallLogs.Endpoint` + `ModelPriceBook`), nên biết được mỗi endpoint tốn bao nhiêu; cột **Endpoint** hiện URL rút gọn, `–` cho log cũ ghi trước khi log lưu endpoint (gộp thành một dòng riêng, giá lùi về bản khai trước của ModelId), đơn giá in / cached / out, và cột **Total Tokens** dùng chung thanh xếp chồng + popover với cột Tokens của AI Call Logs (`wwwroot/js/token-usage.js` + `wwwroot/css/token-usage.css`, mô tả ở [operations.md](operations.md)) — cache read / cache write / uncached input / output cộng dồn theo model, kèm dòng `…% cached`. Bảng By Project dùng cùng ô đó cho cột **Total Tokens** (gộp luôn Prompt/Completion — xem chi tiết trong popover), cộng dồn theo project; xem [cached input](llm-and-prompts.md#cached-input-token-prompt-đọc-lại-từ-cache).
- **Delivery Quality**: độ tin cậy model (tỷ lệ call thành công — không hiện độ trễ), khối **Requirements elicitation** và bảng **theo project**. Trang không có khối kết quả run (tổng run, tỷ lệ hoàn tất/thất bại, thanh outcome), khối rework (revision/bugfix), khối chất lượng code sinh ra, hay danh sách "run thất bại dừng ở stage nào"; tổng run trong năm chỉ dùng để quyết định hiện khối độ tin cậy model hay trạng thái rỗng. Trang **chỉ đo chất lượng** — không có số chi phí hay token nào (tổng chi phí, chi phí/run, cột Cost/Tokens); những số đó xem ở **Usage**. Khối **Requirements elicitation** (tiêu đề không ghi năm — năm đã nằm ở dropdown *Year*; ba thẻ trung bình: lượt user trả lời trong phỏng vấn, số lần Product Brief bị ghi lại sau bản đầu, số ghi chú ghim trên POC — đo trên project **tạo** trong năm có hoạt động; cộng hai thẻ **thời gian sinh trung bình**, tính trên từng **lượt sinh** của project tạo trong năm theo `StartedAt → FinishedAt` của `AgentTask`: Product Brief = task `RequirementAnalysis` hoàn tất có ra tài liệu — bỏ lượt chỉ hỏi thêm `NeedsMoreInfo`; POC = task `PocPreview` dựng mới hoàn tất — bỏ lượt sửa theo revision) và bảng **theo project** nằm ngoài điều kiện "năm có run", vì project đang phỏng vấn chưa có run. Bảng theo project có các cột Replies / Brief rewrites / POC notes — số **trọn đời** project. Hàng là **hợp** của project có run trong năm và project tạo trong năm đã có hoạt động khai thác, nên số hàng không khớp mẫu của thẻ trung bình — dòng ghi chú dưới bảng nói rõ điều này. Sắp theo số run trong năm giảm dần, project chưa có run xếp sau (mới tạo trước).

## Feedback
Người dùng gửi bug/góp ý kèm tối đa 8 file × 50MB (ảnh, PDF, Office, video — whitelist trong `FeedbackAttachmentStore`). TeamDev/Admin triage bằng `FeedbackManage`.

Giao diện (`Views/Feedback/Index.cshtml` + `wwwroot/js/feedback.js`) là **một bảng** để quét/triage: Type,
Title kèm một dòng trích message, người gửi (tên hiển thị `AppUser.DisplayName` tra qua `UserDisplayNameResolver`, không có thì fallback username), ngày, số file đính kèm, Status (chỉ hiện badge, **không sửa
trong bảng**), Actions (xem, xoá — chủ phản hồi hoặc `FeedbackManage`). Message đầy đủ + file (thumbnail
ảnh, link tải) và ô đổi Status (dropdown + nút Save status, chỉ người có `FeedbackManage`) nằm trong
**popup chi tiết** mở khi bấm dòng/nút mắt; nội dung popup render sẵn ở server trong `<template>` từng dòng, JS chỉ clone vào modal.
Form gửi là modal mở từ nút chính **Send feedback** trên command bar.

---

## Lịch sử revision tài liệu sinh ra (version history + diff)
Tài liệu sinh ra bị **ghi đè** ở nhiều luồng (bấm lại "Write Requirement" trên draft; vòng "Yêu cầu
chỉnh sửa" sinh lại BRD/SRS/FSD/UserStories cùng phiên bản) — trước đây lịch sử mất sạch. Nay
`RequirementDocumentGenerator.UpsertDocument` là **chốt chặn duy nhất**: mỗi lần Content được ghi
(lần đầu hoặc ghi đè CÓ thay đổi) nó chụp một **`ProjectDocumentRevision`** (nội dung đầy đủ — không
lưu delta — + `ChangeNote` nguồn gốc: "Write Requirement", "Chỉnh sửa theo nhận xét: ..." v.v.; ghi
lại cùng nội dung thì KHÔNG snapshot). Revision chỉ Add vào change tracker — SaveChanges của caller
lưu **atomic** cùng document, không bao giờ có revision mồ côi. Diff giữa revision liền kề tính **lúc
xem** bằng `DocumentDiffService` (DiffPlex, diff theo dòng, so khớp đúng từng ký tự — thụt lề
khác là dòng khác). UI: nút **Lịch sử** ở modal tài liệu trang Requirements + khung preview Agent Dashboard
(chỉ doc DB-tracked), dùng chung `wwwroot/js/doc-history.js` + endpoint
`Requirements/DocumentRevisions|DocumentRevisionDiff`.

**Kèm ghi chú của chính bản đó.** Với Product Brief, `GetDocumentRevisionDiffQuery` trả thêm các ghi chú
người dùng đã **ghim lên bản xem trước khi revision đó còn là bản hiện hành** (dòng `PocComment`
`Target = Brief` do `ReviseBriefFromNotesUseCase` lưu — xem [requirement-flow.md](requirement-flow.md));
`doc-history.js` render chúng thành khối `.dh-input` ngay TRÊN diff (đoạn bôi đen + nội dung ghi chú +
người ghim), đổi theo revision đang chọn. Không có ghi chú nào ⇒ khối ẩn hẳn — tài liệu kỹ thuật sinh
trong pipeline không có ghi chú ghim, lúc đó `ChangeNote` (đã mang chính nhận xét của người duyệt) nói đủ.

Popup **không** kể lại các lượt chat của người dùng: mỗi lần nhắn thêm là một vòng soạn và duyệt lại, ra
một bản mới; đổ transcript vào thì revision đầu tiên ôm cả buổi phỏng vấn và che mất diff. Ghi chú
thuộc revision nào được khoanh bằng hai điều kiện, cả hai đều cần:

- **Thời gian** `[revision này, revision kế của cùng document)`: ghi chú chỉ ghim được lên bản draft
  đang hiện hành, và gửi đi là khởi động vòng soạn ra revision kế tiếp.
- **`BriefVersion` trùng `VersionName` hiện tại của document**: `ApproveRequirementUseCase` đổi draft →
  V{n} cho file và ghi chú cùng lúc. Thiếu điều kiện này thì revision cuối của V1 — khoảng thời gian mở ở
  đầu trên — nhặt nhầm ghi chú của bản draft V2 sinh sau.

Ghi chú đã thu hồi (`WithdrawnAtUtc`) không hiện. Quote được lưu tối đa 1000 ký tự, ghi chú 4000 ký tự
(`ReviseBriefFromNotesUseCase`).

## Prompt Evals — golden set + LLM-judge
Trả lời câu "sửa prompt/đổi model xong, chất lượng LÊN hay XUỐNG?" bằng số thay vì cảm tính:
- **`EvalScenario`** (golden set): một tình huống = (template prompt dưới `/Prompts` + đầu vào mô
  phỏng + tiêu chí chấm). System prompt lấy **nội dung hiện hành** của file template lúc chạy, nên
  cùng bộ scenario đo được các phiên bản prompt khác nhau.
- **`EvalRun`/`EvalResult`**: một run chạy mọi scenario đang bật (lọc được theo template) với model
  MỤC TIÊU rồi để model **JUDGE** chấm 1–5 theo tiêu chí (prompt `Eval/judge.v1.md`, parse bằng
  `EvalJudgeParser`). Run chạy **nền** bởi `EvalRunWorker` (poll Queued như `AgentTaskWorker`; run
  Running mồ côi sau restart → Failed); UI poll tiến độ, xem chi tiết từng scenario và **so sánh 2
  run** theo từng scenario (khớp bằng `EvalScenarioId`).
- Lời gọi eval **tái dùng** middleware `ModelCallLoggingChatClient` (deadline/trần token/map lỗi)
  nhưng với `NullModelCallLogger`: KHÔNG ghi `AgentModelCallLogs` (bảng đó FK cứng Project/Agent) và
  không qua budget guard theo-project — token/lỗi đã nằm trên `EvalResult`.
- Model & scenario tham chiếu bằng **Guid + snapshot tên, không FK** (như `AgentModelCallLog`): xoá
  model/scenario không bị chặn và không mất lịch sử điểm.
- **Chấm theo TỪNG tiêu chí** (`EvalResult.CriteriaJson`): judge trả kèm `criteria[]` — mỗi dòng
  tiêu chí của scenario được đánh đạt/trượt và ghi chỗ trượt — render thành checklist ✓/✗ trong chi
  tiết run. Một điểm tổng chỉ nói "có vấn đề"; danh sách này nói vấn đề nằm ở DÒNG NÀO, nếu không
  mỗi lần điểm tụt lại phải đọc `JudgeReasoning` rồi đoán. Đây là phần **mở rộng, không bắt buộc**:
  judge/kết quả cũ không có nó thì `CriteriaJson` null và điểm vẫn hợp lệ (`EvalJudgeParser` bỏ qua
  phần tử rác từng cái). Lưu nguyên JSON, không dựng bảng con — dữ liệu này chỉ đọc kèm kết quả,
  không bao giờ bị truy vấn/lọc riêng.
- **Huỷ run** (`EvalRun.CancelRequestedAt` + `EvalRunStatus.Cancelled`): controller chỉ ĐẶT CỜ, còn
  `EvalRunnerService` đọc lại cờ giữa hai scenario rồi mới chốt trạng thái — worker chạy ở
  scope/DbContext khác nên giật trạng thái từ ngoài sẽ đụng độ lần `SaveChanges` kế tiếp của nó, và
  huỷ giữa một lời gọi LLM đang bay không cứu được token của lời gọi đó (điểm cắt rẻ nhất là ranh
  giới scenario). Run Queued thì chốt `Cancelled` ngay vì chưa ai đụng tới. Kết quả đã chạy xong
  được GIỮ (đã trả tiền rồi) và vẫn tính vào điểm TB; `Error` ghi rõ dừng ở x/y. Restart giữa chừng:
  run mồ côi CÓ cờ huỷ → `Cancelled` (kết cục người dùng muốn), không cờ → `Failed` như cũ.
- **Chặn chạy trùng** (`StartEvalRunUseCase`): đã có run Queued/Running cùng (target, judge,
  promptKey) thì từ chối — nút chạy nằm sau một modal + redirect nên bấm hai lần là chuyện thường,
  và lần thứ hai không cho thêm thông tin gì ngoài hoá đơn LLM thứ hai.
- **Ước lượng chi phí** trước khi chạy (`GetEvalPageQuery.BuildCostEstimatesAsync`): trung bình chi
  phí THẬT của chính từng scenario ở ≤5 run Completed gần nhất, thiếu thì mượn trung bình cùng
  `Kind` (scenario `Interview` đắt gấp nhiều lần `Prompt` nên không được chia đều). Cộng/chia làm
  trong bộ nhớ, KHÔNG đẩy xuống SQL: Sqlite (Development/test) lưu decimal dạng TEXT nên `AVG`/phép
  cộng phía DB cho ra số sai.
- Bảng Runs lọc + phân trang **phía server** (`_Pager` như Audit/Models/Projects) và xoá được run đã
  kết thúc (`DeleteEvalRunUseCase`; FK Cascade dọn `EvalResults`, run đang chạy phải huỷ trước để
  không xoá dưới chân worker). Bảng Scenarios mang điểm lần chấm gần nhất (truy vấn tương quan —
  golden set chỉ vài chục dòng).
- **Chấm TẤT ĐỊNH đi trước judge** khi template có bộ chấm bằng code. Hiện có một: thiết kế màn hình
  (`UiUx/ux-blueprint.v1.md`, `UxBlueprintEvalScorer`). Golden set của nó (`Services/Requirements/Ux/UxGoldenCases` — ba ca
  thật rút gọn: Locker, JD Library, Training Plan, mỗi ca từng làm bảng màn hình cũ hỏng theo một kiểu) được
  seed thành scenario với đầu vào ĐÚNG định dạng production (`UxDesignService.RenderDesignRequest`). Đầu ra
  đi qua chính chuẩn hoá của production (`UxBlueprintBuilder.FromDraft`) rồi `UxBlueprintLint` +
  `UxJourneyAnalyzer` — đo bản MODEL trả, TRƯỚC vòng vá tất định `Repair` (vá xong thì bản nào cũng sạch,
  thước mất nghĩa) — và ra bộ chỉ số của [bản thiết kế UX](requirement-flow.md#pattern-library-và-các-luật-lint)
  (số màn, màn trên mỗi đối tượng, đổi màn trung bình mỗi luồng, menu dài nhất, số lỗi/cảnh báo lint kèm mã).
  Bộ chỉ số được ghi đầu `JudgeReasoning` và đưa cho judge kèm câu *"tin chúng, đừng tự đếm lại"*: judge
  chấm phần ngữ nghĩa trên cùng một sự thật đếm được, và so hai run thì so được cả con số chứ không chỉ điểm
  1–5. Cùng bộ golden set chạy trong test (`UxGoldenSetTests`): bản thiết kế TỐT của mỗi ca phải sạch lỗi,
  bản XẤU phải bị bắt đúng mã luật — đổi lint mà làm lệch thước thì test đỏ trước khi số eval lệch.
- Phân quyền: `EvalView`/`EvalManage` (màn hình "Prompt Evals" trong `PermissionCatalog`; TeamDev
  được seed mặc định).

### Eval tầng PHỎNG VẤN (`EvalScenarioKind.Interview`)
Golden set cũ đo **một lượt**: một đầu vào → một câu trả lời → judge chấm. Chất lượng yêu cầu lại do
CẢ cuộc phỏng vấn quyết định, nên `EvalRunnerService` có thêm nhánh `Interview`: một model đóng vai
người dùng nghiệp vụ theo hồ sơ persona (`Prompts/Eval/persona.v1.md`), BA hỏi và persona trả lời qua
nhiều lượt tới khi BA mời bấm "Write Requirement" hoặc chạm trần lượt. Kết quả gồm **số đo tất định**
(`InterviewTranscript.Measure`: số lượt, có tới đích không, số lượt hỏi dồn nhiều câu, số lượt hỏi mà
quên gợi ý) cộng điểm judge trên toàn transcript. Đây là tầng duy nhất trả lời được "sửa prompt hôm
nay làm cuộc phỏng vấn ngắn đi hay dài ra, có còn tới đích không". Ranh giới hiện tại: eval dừng ở
cuộc phỏng vấn, chưa chạy tiếp Brief/Spec/POC (những bước đó cần project thật + agent + browser).

## Kiểm toán trọng tài
Trả lời câu "model của [lượt trọng tài](requirement-flow.md#lượt-trọng-tài-interviewjudge) phán đúng tới đâu —
có dùng tiếp được không" bằng số, trên **chính các lượt đã ghi** trong `AgentModelCallLogs` (mục đích
`BATurnJudge` / `BATurnSignalJudge` / `BACoverageQuestionJudge`), không phải trên tình huống dựng tay. Dòng
`BATurnJudge` ghi trước khi lượt BA tách làm hai lời gọi phán đủ năm trường; kiểm toán chỉ chấm `repeats` của
chúng. Trang `Evals/JudgeAudits` (nút
**Judge Audit** trên Prompt Evals); dữ liệu ở `JudgeAuditRuns` / `JudgeAuditCases`
([data-model.md](data-model.md#nhóm-vệ-tinh)).

**Hai chế độ của một run:**

| Chế độ | Khi nào dùng | Đáp án chuẩn |
|---|---|---|
| **Chạy lại** (chọn model ứng viên) | TRƯỚC khi đổi model của suất trọng tài ([Model theo vai trò](llm-and-prompts.md#suất-model-dùng-chung-model-theo-vai-trò)): gửi lại **nguyên văn** đầu vào của từng lượt đã log cho model ứng viên, so với phán quyết đã lưu | Hai phán quyết trùng ⇒ lấy luôn (không tốn lời gọi). Lệch ⇒ hỏi model **trọng tài phân xử**. Tick "hỏi trọng tài cả lượt trùng" để đếm cả lỗi mà hai model cùng mắc (mặc định thì con số là **cận dưới** của tỷ lệ sai) |
| **Chấm phán quyết đã lưu** (không ứng viên) | SAU khi một model đã chạy thật một thời gian: lọc "chỉ lượt do model này phán" | Trọng tài phân xử chấm **mọi** lượt lấy mẫu |

**Cách chấm** (`JudgeAuditScoring`). Mỗi phán quyết được đổi thành một tập **khẳng định** (`repeats: Q2`,
`emptyChips: Q1 · Khác`, `asksForFile: có`, `drop: Q3` — `JudgeAuditSubject`), đọc theo đúng kiểu không tin của
các chốt chặn (số thứ tự ≤ 0 bị bỏ; lý do và `evidence` của `drop` không tính — kiểm toán đo điều MODEL phán là phải xoá, không đo hai cửa mà code còn
giữ riêng cho `answered`, xem [requirement-flow.md](requirement-flow.md)). So
với đáp án chuẩn theo **từng trường**: *đúng*, *phán thừa*, *phán sót*, precision, recall, kèm hai con số cả lượt —
**% khớp hoàn toàn** và **% lượt có phán thừa**. Không có con số "% đúng" chung: phần lớn lượt có phán quyết rỗng
nên một model luôn trả rỗng cũng "đúng" trên 90%; và với `repeats`/`emptyChips`/`drop`, phán thừa là **xoá oan**
một thứ người dùng cần thấy, còn phán sót chỉ là để lọt về hành vi khi chưa có phanh. Phán quyết đã lưu được chấm
**theo từng model nguồn** — một khoảng lấy mẫu có thể trộn lượt của hai model (đổi model giữa kỳ, hoặc lượt lùi về
model BA khi model trọng tài lỗi hạ tầng). Điểm tính **lúc xem** từ các case, không lưu sẵn.

**Luật của runner** (`JudgeAuditRunnerService`, chạy nền bởi `EvalRunWorker` cùng các run eval):

- **Lấy mẫu ngẫu nhiên** trong bộ lọc (mục đích, model nguồn, khoảng ngày UTC — "đến ngày X" gồm cả ngày X), chỉ
  lời gọi thành công. Xáo trong bộ nhớ với hạt giống theo id run; lọc ở SQL nhờ index `(Purpose, CreatedAt)`.
- **Đi đúng đường của production**: một `LlmClient` thật (`ChatStructuredAsync`, cùng cơ chế tự hạ mức structured output, cùng
  lần đòi lại JSON) nhưng với logger no-op và không budget guard theo project — như Prompt Evals. Không ghi
  `AgentModelCallLogs`: dòng mới mang mục đích trọng tài sẽ lọt vào mẫu của lượt kiểm toán sau, và chi phí sẽ rơi
  vào project của người dùng. Chi phí nằm trên case/run.
- **Chỉ dựng lại lượt gốc** (`JudgeLogRequest`): một system + một user, toàn chữ. Dòng log của **lần đòi lại
  JSON** bị bỏ qua (cùng một lượt với dòng ngay trước — đếm cả hai là đếm đôi) và không chiếm chỗ trong mẫu.
- **Phán quyết không đọc được** lưu là tập rỗng kèm cờ — đúng hiệu lực fail-open của nó ở production — nhưng đưa
  cho trọng tài phân xử đúng là "không đọc được".
- **Trọng tài phân xử** (`Eval/judge-audit-arbiter.v1.md`) nhận nguyên văn system prompt **gốc trong log** (tức đúng
  phiên bản prompt lúc đó), đầu vào, và các phán quyết dán nhãn A/B — không lộ tên model. Trả `{verdict, notes}`.
- Lỗi từng lượt (ứng viên lỗi, trọng tài trả sai định dạng) ghi vào case và **không tính điểm**; chỉ lỗi mức run
  mới đánh Failed. Huỷ là cờ hợp tác, restart giữa chừng thì case đã chấm vẫn giữ — y như run eval.

**Đọc kết quả.** Trang chi tiết liệt kê tới 200 lượt lệch kèm **đầu vào trọng tài đọc lại từ log gốc** và lời
giải thích của trọng tài phân xử. Đáp án chuẩn cũng do một model đưa ra: đọc lại vài chục lượt lệch trước khi tin
hẳn vào con số. **Phân quyền**: xem cần `EvalView` + `ProjectsViewAll`, tạo/huỷ cần thêm `EvalManage` — trang hiện
lại trích hội thoại của mọi project, nên quyền xem eval một mình không đủ.
