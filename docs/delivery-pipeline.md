# Delivery Pipeline

> Đây là "động cơ 2": pipeline nền chạy bất đồng bộ qua hàng đợi, có cổng duyệt của con người giữa mọi bước.
> Động cơ còn lại (chat BA) nằm ở [requirement-flow.md](requirement-flow.md).

## Pipeline nền — worker & hàng đợi

```
IWorkflowOrchestrator.Start...WorkflowAsync           [Services/Workflows]
   tạo WorkflowRun + AgentTask đầu tiên (Status=Queued)

AgentTaskWorker : QueuePollingWorker                   — dispatch mỗi 2 GIÂY
   lấy các AgentTask Queued cũ nhất (index (Status, CreatedAt)), tối đa
   Workers:MaxConcurrentAgentTasks task chạy SONG SONG — mỗi PROJECT một task
   một thời điểm (chung workspace); claim Queued→Running nguyên tử qua
   concurrency token (AgentTask.Status) nên không bao giờ chạy đôi một task
   rồi giao cho handler resolve KEYED theo AgentTaskType       [Workflows/TaskHandlers]
     ├► RequirementAnalysis / AiDesignSpec / TechnicalDocs → handler riêng
     └► mọi loại khác → AgentRunTaskHandler
          └► AgentRunService.RunAsync(projectId, agentId, prompt)   [Services/Agents]
               Microsoft Agent Framework tự lo vòng: LLM ⇄ tool cho tới khi xong
          └► cập nhật Task.Output; DeliveryPipelineAdvancer: còn bước kế → run dừng
             WaitingForHuman (cổng duyệt); hết bước → Completed; lỗi → Failed (worker)
```

Điểm cốt lõi: **worker là generic** — nó không biết gì về từng vai. "Ai làm sau ai" nằm ở dữ liệu khai báo `DeliveryPipeline.Steps`; việc enqueue bước kế nằm ở `ApproveStageUseCase` (vì giữa các bước có cổng duyệt). Mặc định `MaxConcurrentAgentTasks = 1` (tuần tự như trước — an toàn cho LLM tự host); tăng lên khi endpoint model chịu tải song song để nhiều project không phải xếp hàng chờ nhau.

**Chống double-submit ở cổng duyệt:** `WorkflowRun.Status` và `AgentTask.Status` là **concurrency token** (EF thêm `AND Status = @original` vào mọi UPDATE — không đổi schema, chạy được cả Sqlite). Hai người cùng bấm Duyệt/Chỉnh sửa/Từ chối một cổng thì chỉ một bên thắng; bên thua nhận `DbUpdateConcurrencyException` và các use case cổng duyệt trả về "không còn bước chờ duyệt" thay vì enqueue task trùng.

## Tiến độ realtime

`WorkflowProgressReporter` (singleton, in-memory) nhận event tiến độ từ agent run (bước "thinking", tool call, token) và đẩy ra UI qua:
- `GET /Requirements/WorkflowStatus?projectId=&runId=&afterSeq=` — poll JSON tăng dần theo `afterSeq`;
- `GET /Requirements/WorkflowStream` — Server-Sent Events;
- Agent Dashboard có bộ endpoint tương tự (`/AgentDashboard/WorkflowStatus`, `ActiveAgents`, `AgentActivity`...).

Vì reporter là in-memory, **restart app là mất tiến độ live** (trạng thái bền vẫn nằm trong DB).

### Ai nói gì ở mốc kết thúc

Một lượt chạy có nhiều tầng cùng chạm tới thời điểm "xong", và mỗi tầng chỉ được nói **phần của
mình** — nếu không, feed hiện mấy dòng liền kề nói lại đúng một việc:

| Tầng | Kind | Nói về |
|---|---|---|
| Service (`ProductBriefDraftService`, `RequirementDocsService`) | `final` | **Vừa tạo ra cái gì**; `detail` mang lời nhắn của agent |
| `DeliveryPipelineAdvancer.AdvanceLinearPipelineAsync` (và handler của bước chỉ có một bước) | `completed` | **Run chuyển sang trạng thái gì** — chờ duyệt bước nào, người dùng làm gì tiếp, hay workflow đã hết bước |
| Banner ở `requirement-workflow.js` | (không phải event) | Dải trạng thái cuối — giữ phần CTA (link mở tài liệu / dashboard) |

Hệ quả thực tế: bước nào đã đi qua `AdvanceLinearPipelineAsync` thì **không** tự phát thêm mốc
`completed` của riêng nó, vì hàm đó đã phát mốc chuyển trạng thái rồi.

Bản đồ `kind` → icon dùng chung ở `wwwroot/js/site.js` (`EVENT_ICON_CLASS`); `final` và `completed`
cùng là dấu tích nhưng khác nét (viền / đặc) để phân biệt hai tầng.

Cùng luật đó áp cho khung chứa: **panel tiến độ trong chat không có tiêu đề lẫn badge trạng thái riêng**.
Nó là một bong bóng BA như mọi lượt chat khác — nhãn "BA" đứng NGOÀI khung theo `.req-who` và gộp theo
chuỗi lượt BA liền kề — còn dòng đầu trong khung chỉ ghi **tên bước đang chạy** (`.wf-sub`). Một badge
"Completed" ở đầu panel là tầng thứ tư nói lại đúng điều hàng `Banner` của bảng trên đã nói, và một tiêu
đề "Requirement Progress" thì nói lại tên bước ngay dưới nó.

---

Pipeline là **dữ liệu khai báo** ở `Services/Workflows/DeliveryPipeline.cs` — thêm/chèn vai = thêm một dòng, không sửa worker.

## Bảng các bước (thứ tự phần tử = thứ tự hand-off)

| # | Stage (`WorkflowStageKey`) | Agent | `AgentTaskType` | Input | MaxSteps | Prompt template |
|---|---|---|---|---|---|---|
| 1 | `PocPreview` | Developer | `PocPreview` | AI Design Spec | 18, **nới theo số màn hình** của spec\*\* | `Developer/poc-preview.v1.md`; ở [định dạng spec](workspace-and-poc.md#định-dạng-spec-đặc-tả-màn-hình-ir) là `Developer/poc-preview-spec.v1.md` (cả khối UAT fix cũng nối sau prompt này) |
|   | ↳ *cổng kịch bản nghiệm thu* | — | — | — | — | máy chạy bộ UAT, xem [Cổng kịch bản nghiệm thu](#cổng-kịch-bản-nghiệm-thu-poc-chỉ-tới-tay-người-dùng-khi-bộ-uat-đạt) |
| 2 | `ArchitectureDesign` | Tech Lead | `ArchitectureDesign` | AI Design Spec | 12 | `TechLead/architecture-design[-bosch].v1.md` |
| 3 | `Implementation` | Developer | `Implementation` | Output bước trước | 40 | `Developer/implementation[-bosch].v1.md` |
|   | ↳ *cổng biên dịch* | — | — | — | — | máy chạy build, xem [Cổng biên dịch](#cổng-biên-dịch-implementation--buildfix) |
| 4 | `CodeReview` | Tech Lead | `CodeReview` | Output bước trước | 12 | `TechLead/code-review.v1.md` |
| 5 | `Testing` | Tester | `Testing` | Output bước trước | 8 | `Tester/testing.v1.md` |
| 6 | `PullRequest` | Developer | `PullRequest` | Output bước trước | 6 | `Developer/pull-request.v1.md` |

\*\* Mọi vòng của POC đi agent loop (đường dựng một lượt `PocOneShotBuilder` đã gỡ vì lời gọi dài vượt trần thời gian của gateway). Prompt nhắm ~8–10 bước (gom 2–3 màn mỗi `AppendPocContent`, script tự audit, mỗi vòng sửa là một `FixPocAndAudit` — xem [workspace-and-poc.md](workspace-and-poc.md#dựng-poc-bằng-agent-nhiều-bước-gom-việc-vào-ít-lượt)), nhưng số call nối nội dung vẫn tăng theo số màn hình khi model không gom, nên trần ngân sách bước suy từ số màn hình spec khai báo — `DeliveryPipeline.PocStepBudget` (≈ `10 + 1.5×số màn hình`, trần `PocMaxStepsCeiling = 30`). Chỉ NỚI, không siết dưới con số khai báo: `MaxSteps` là trần chứ không phải mức tiêu.

**Bước `TechnicalDocs` đang tạm tắt** (dòng của nó trong `DeliveryPipeline.Steps` được comment lại): duyệt POC xong là sang thẳng `ArchitectureDesign`. Không bước nào phía sau đọc BRD/SRS/FSD/UserStories, nên việc sinh code không bị ảnh hưởng. Handler (`TechnicalDocsTaskHandler` → `RequirementDocsService.GenerateTechnicalDocsAsync`, không qua agent + prompt chung), prompt `BusinessAnalyst/technical-docs.v1.md` và giá trị enum vẫn giữ; bật lại bằng cách bỏ comment dòng đó, giữa `PocPreview` và `ArchitectureDesign`. Đừng tắt/bật khi còn run dừng ở `TechnicalDocs`: stage không có trong `Steps` thì `Next` trả `null` và run bị coi là hoàn tất.

**Bước Architecture làm gì tuỳ Generation Mode:**

- *Use Bosch Template* — công nghệ đã chốt (.NET 8 + Angular). Bộ khung được đổ vào workspace **trước** bước này (`AgentRunTaskHandler.NeedsBoschTemplate`), Tech Lead đọc khung thật rồi ánh xạ yêu cầu vào từng tầng. Chưa cấu hình URL template thì nút Approve ở cổng POC đã chặn (`ApproveStageResult.MissingBoschTemplate`) và bảo đổi Generation Mode hoặc cấu hình template, thay vì mở một bước chắc chắn hỏng — xem [workspace-and-poc.md](workspace-and-poc.md#khung-bosch--tải-source).
- *Let TechLead Define* — Tech Lead chốt ngôn ngữ, database, design pattern, thư viện và cấu trúc thư mục ở mục `## Technology Decisions`; Developer làm đúng theo đó, Code Review đối chiếu lại. Ngôn ngữ giới hạn ở .NET hoặc Node.js thuần vì [cổng biên dịch](#cổng-biên-dịch-implementation--buildfix) chỉ chấm được hai loại này.

Ở cả hai mode, bản kiến trúc bắt buộc có mục riêng `## Database Design` (quan hệ, từng bảng, index, bước chuyển trạng thái, vòng đời dữ liệu, giả định cần xác nhận; khung Bosch thêm phần thay đổi so với schema của khung). Đây là chỗ chốt database trước khi sinh code: chưa ổn thì **Request revision**, không cần một bước pipeline riêng vì database, API và phân quyền phụ thuộc nhau. Developer tạo schema đúng mục này, Code Review đối chiếu từng bảng. Mục `## Demo vs Production` tách thứ chỉ có trong bản demo (đổi vai bằng dropdown, dữ liệu mẫu) khỏi thứ bản thật phải làm (đăng nhập, dữ liệu gốc), để Developer không chép đồ của demo vào sản phẩm.

Người duyệt đọc bản kiến trúc ở danh sách tài liệu của Agent Dashboard (`03_Architecture`): `GetDocumentPreviewQuery` vẽ file `.md` trong workspace thành HTML (bảng thật, HTML thô bị vô hiệu) với trần 200.000 ký tự; các loại file khác vẫn là chữ thô, cắt ở 12.000.

Developer đọc bản kiến trúc từ **file** `03_Architecture/architecture-design.md`, không chỉ từ `{{input}}`: sau một vòng chỉnh sửa, output của task mới nhất chỉ là danh sách thay đổi (theo `Shared/revision.v1.md`), không phải toàn bộ thiết kế.

Ngoài chuỗi tuyến tính còn **hai** bước sửa lỗi, cả hai cố tình không nằm trong `Steps` vì chúng là CHU TRÌNH chứ không phải hand-off:

- **`BugFixStep`** (Developer, `BugFix`, MaxSteps 30) — vòng quanh Testing, xem [Chu trình tự sửa lỗi](#chu-trình-tự-sửa-lỗi-testing--bugfix-không-cần-cổng-duyệt).
- **`BuildFixStep`** (Developer, `BuildFix`, MaxSteps 30) — vòng quanh Implementation, xem [Cổng biên dịch](#cổng-biên-dịch-implementation--buildfix).

## Cổng duyệt (gates) — trạng thái `WaitingForHuman`

Mỗi bước chạy xong, run **dừng** ở `WaitingForHuman`. Trên **Agent Dashboard** (yêu cầu quyền `DeliveryAdvance`), người duyệt có 4 lựa chọn (ở cổng POC chỉ còn **Approve** — xem hai dòng Request revision / Reject):

| Hành động | Use case | Hệ quả |
|---|---|---|
| **Approve & continue** | `ApproveStageUseCase` | Resolve input theo `InputSource` (spec hoặc output task Completed mới nhất — tức bản đã-sửa nếu có revision) → enqueue bước kế. Còn bật **hai hàng đợi học**: (a) `AgentTask.PendingLessonHarvest` cho mọi task revision của chính bước vừa duyệt — xem [Học từ nhận xét ở cổng duyệt](#học-từ-nhận-xét-ở-cổng-duyệt); (b) **riêng cổng POC** thêm `Project.PendingPocFeedbackHarvest`: duyệt bản demo là lúc mọi ghi chú trên nó thành một tập ĐÃ ĐÓNG, đáng chắt thành bài học cho bộ câu hỏi của BA. Cổng chỉ bật cờ, việc chắt lọc chạy nền ở task kế, xem [requirement-flow.md](requirement-flow.md#vòng-học-chạy-ở-cổng-duyệt). Duyệt cổng POC còn **chốt đặc tả màn hình** (`poc-screens.approved.json`) và dựng gói bàn giao cho dev/BA sau khi lưu thành công — lỗi chỉ log, xem [workspace-and-poc.md](workspace-and-poc.md#gói-bàn-giao-cho-dev-và-ba-04_implementationhandoff) |
| **Request revision** (kèm nhận xét) | `RequestStageRevisionUseCase` | Enqueue lại **đúng bước hiện tại**: `Input` giữ NGUYÊN BẢN, nhận xét nằm riêng ở `AgentTask.RevisionFeedback`; prompt gốc + nối khối `Shared/revision.v1.md`. Trần `MaxRevisionRounds = 3` mỗi bước (đếm bằng số task có `RevisionFeedback != null` cùng loại trong run). **Riêng cổng POC: nút này KHÔNG có trên Agent Dashboard** — cổng POC ở đây chỉ còn Approve, và use case trả `PocGateUsesPocReview` nếu lời gọi không mang `onlyStage: PocPreview`. Mọi yêu cầu sửa bản demo (kể cả của đội delivery) là ghim ghi chú ở trang POC Review rồi **Send note**: ghi chú được phân loại trước, chỉ nhóm "chỉnh demo" mới tới đây (`DispatchPocFeedbackUseCase`), nhóm hiểu sai yêu cầu / sửa thiết kế đi về BA / bản thiết kế UX — xem [workspace-and-poc.md](workspace-and-poc.md#poc-demo). Lý do: đường Dashboard cũ gom MỌI ghi chú `Open` cho Developer vá HTML, kể cả ghi chú thực chất là lỗi requirement — bản vá bị ghi đè ở lần dựng lại POC kế tiếp còn Brief vẫn sai. Ghi chú gom vào nhận xét kèm màn hình + CSS selector từng phần tử để Developer sửa đúng chỗ, rồi chuyển `Sent`. Vòng sửa xong, các ghi chú ấy còn được chắt lọc thành **quy ước trình bày của dự án** để chúng sống sót khi POC bị dựng lại — xem [workspace-and-poc.md](workspace-and-poc.md#góp-ý-giao-diện-sống-sót-qua-một-vòng-dựng-lại-poc-poc-ui-conventionsjson). Bài học cho bộ câu hỏi của BA thì KHÔNG rút ở đây: nó đợi tới lúc bản demo được duyệt |
| **Reject** | `RejectStageUseCase` | Hủy run (`Canceled`) — quay về chat BA sửa requirement, Approve lại tạo run phiên bản kế. **Ngoại lệ: cổng POC không Reject được** (`PocGateNotRejectable`) — POC sai nghĩa là requirement sai, việc của user; sửa bản demo thì qua trang POC Review (xem dòng trên) |
| **Retry this step** | `RetryWorkflowUseCase` | Đẩy lại đúng task Failed vào hàng đợi; lượt agent của nó **chạy tiếp từ bước bị hỏng**, không làm lại từ đầu — xem [Thử lại là chạy tiếp](#thử-lại-là-chạy-tiếp-checkpoint-của-lượt-agent). Nút phụ **Chạy lại từ đầu** (`restart = true`) bỏ phần đã làm |

Triết lý: *xem trước rẻ (POC) → chốt từng cổng → mới đầu tư bước đắt (full code)*. Kết quả chỉ *gần* đúng thì đừng Reject — dùng "Request revision", rẻ hơn nhiều.

### Điều người duyệt phải biết trước khi bấm Approve

`DeliveryGateNotices` rút từ sản phẩm của bước đang chờ duyệt những điều không được để chìm trong tài liệu dài, và
`GetWorkflowStatusQuery` đưa chúng lên ngay trên nút duyệt của Agent Dashboard:

| Cổng | Nói gì |
|---|---|
| Architecture | các giả định mang nhãn `[Business]` trong bản kiến trúc — điều Tech Lead tự quyết về **nghiệp vụ** mà chưa ai xác nhận |
| Implementation | code đã được kiểm tới đâu, đọc từ `build-report.md`: chạy được và qua kịch bản / build xanh nhưng app gãy / build xanh nhưng chưa ai chạy thử / **chưa hề được kiểm** |

Lý do: [cổng biên dịch](#cổng-biên-dịch-implementation--buildfix) cố ý cho qua khi không đo được, nên thiếu dòng này thì
"đã kiểm và đạt" với "chưa hề kiểm" trông giống hệt nhau. Chỉ báo, không chặn. Cổng POC có bản tương ứng ở trang POC
Review — xem [workspace-and-poc.md](workspace-and-poc.md#poc-demo).

### Học từ nhận xét ở cổng duyệt

Một nhận xét ở "Request revision" mới chỉ sửa được **dự án này**: nó đi vào task chỉnh sửa rồi hết vòng
đời. Nhưng nó cũng là bằng chứng vai đó **làm chưa đúng ngay lượt đầu** — và điều đó lặp lại ở dự án sau.
`StageRevisionMemoryService` chắt nhận xét thành bài học cho vai, lưu vào cùng bảng `AgentChecklistItem`
với checklist của BA (khóa phân biệt là `AgentId`), rồi `AgentRunService` nạp lại vào system prompt của
đúng vai đó ở mọi dự án sau. Quản trị ở màn **Agents → chọn vai → Checklist học được**.

| Điều | Cách làm | Vì sao |
|---|---|---|
| Khi nào học | Ở mốc người duyệt bấm **Duyệt** một bước họ TỪNG yêu cầu chỉnh sửa | Chỉ lúc ấy mới biết nhận xét dẫn tới kết quả họ chấp nhận. Bước bị bỏ dở hoặc bị Từ chối không bao giờ vào hàng đợi |
| Không góp ý gì | **Không học gì**, không tốn lời gọi LLM nào | Với vai kỹ thuật, duyệt thẳng đúng nghĩa là "đạt". Đây là điểm khác BA — BA còn có lưới đỡ `Conversation` vì Brief đúng ngay vẫn có thể do người dùng tự khai bù |
| Hàng đợi | Cờ `AgentTask.PendingLessonHarvest`, không phải cột trên `Project` | Một lần drain có thể phải xử lý nhiều bước của nhiều vai; mỗi task đã mang sẵn nhận xét + vai của nó. Cờ bool cũng làm việc này idempotent |
| Bucket | **Luôn** bucket chung (`DepartmentCode = null`) | Bài học kỹ thuật không phụ thuộc phòng ban. Chẻ theo phòng ban như BA nghĩa là mỗi bucket tự học lại từ đầu, mỗi bucket vài mục — xem [requirement-flow.md](requirement-flow.md#bucket-của-checklist-học-được) |
| Bước `TechnicalDocs` | Bị bỏ qua (hạ cờ, không gọi LLM) | Bước này do BA chạy qua `RequirementDocsService`, không qua `AgentRunService` — bài học học được ở đấy sẽ không bao giờ được đọc lại |
| Trần | Tối đa **2** bài học một vòng; `{ "items": [] }` là câu trả lời hợp lệ và thường gặp | Phần lớn nhận xét chỉ đúng cho riêng dự án đó. Thà không học gì còn hơn nhồi một quy tắc vô nghĩa vào prompt của mọi dự án sau |
| Trùng và nhiễu | Như checklist BA: quy tắc đã có thì trỏ mã `reinforces` (ghi một lần gặp, không thêm câu); quy tắc mới chờ dự án thứ hai mới vào prompt; vượt trần đẩy ra theo điểm; vòng gộp dọn câu trùng ý | Bucket chung của vai kỹ thuật nhận nhận xét của MỌI dự án — đây là bucket đầy nhanh nhất. Chi tiết: [requirement-flow.md](requirement-flow.md#chống-trùng-và-nhiễu-khi-checklist-lớn-dần) |

Prompt chắt lọc: `Shared/stage-revision-lesson.v1.md`. Vòng chạy nền qua cửa duy nhất
`RequirementMemoryHarvester` cùng ba đường học của BA, **fail-open** như chúng: lời gọi lỗi ⇒ hàng đợi
đứng yên, task sau gộp bù. Mục người dùng TẮT đi kèm mọi vòng sau làm **danh sách cấm** nên bài học sai
không quay lại — cùng luật với checklist BA, xem
[requirement-flow.md](requirement-flow.md#vòng-học-chạy-ở-cổng-duyệt).

### Dải timeline hiện ở mọi project, kể cả project vừa tạo

`GetWorkflowStatusQuery` **luôn** trả đủ các bước theo `DeliveryPipeline.Steps`; khi project chưa có
run delivery nào (mới tạo, hoặc mới chỉ có run phía requirement) thì mọi bước mang trạng thái
`pending` và `HasWorkflow = false`. Dashboard nhờ đó hiện lộ trình POC → … → PR ngay từ đầu — kèm
badge "Chưa bắt đầu" và một dòng chỉ đường sang màn hình Requirements — thay vì một khoảng trống
khiến người dùng tưởng màn hình hỏng. Các nút cổng duyệt vẫn ẩn cho tới khi có run delivery thật:
danh sách bước là **thông tin**, quyền hành động vẫn bám trạng thái run.

## Cổng biên dịch (Implementation ⇄ BuildFix)

Bước POC có bốn tầng kiểm bằng máy (`AuditPocContent`, `PocUatCoverage`, `PlaywrightPocRuntimeChecker`,
`PocCrossScreenConsistency`). Bước sinh code THẬT trước đây có **không tầng nào**: prompt chỉ *khuyến
khích* agent tự chạy build ("nếu môi trường cho phép"), bước Testing cũng chỉ *có thể* build, còn
`TestVerdictParser` coi verdict không rõ là PASS. Hệ quả: một dự án không biên dịch nổi vẫn đi hết
pipeline tới bước tạo Pull Request mà không chốt nào đỏ lên.

Nay mỗi task `Implementation` và `BuildFix` chạy xong thì **app tự chạy build thật** trước khi run được
đi tiếp — `ImplementationBuildVerifier`, gọi từ `DeliveryPipelineAdvancer.TryAdvanceBuildGateAsync`:

```
Implementation xong ──► CỔNG BUILD ──ĐỎ──► BuildFix (Developer sửa) ──► CỔNG BUILD ──► …
                            │                        (tối đa MaxBuildFixAttempts = 3 vòng)
                            └──XANH / BỎ QUA──► cổng duyệt bước kế (Code Review)
```

**Build cái gì** do `BuildCommandPlanner` dò từ chính nội dung workspace, cho TỪNG repo đích
(xem [workspace-and-poc.md](workspace-and-poc.md#repo-đích-của-dự-án)): `.sln` nông nhất → `dotnet build`
(truyền TÊN FILE, vì thư mục hai `.csproj` thì `dotnet build` trần báo "found more than one project");
không có `.sln` thì `.csproj`; `package.json` **có script `build` thật** thì `npm install` + `npm run build`.
Rồi tới **test tự động do Developer viết kèm**: mỗi project test .NET chạy `dotnet test`, `package.json` có script
`test` thật (không phải câu mặc định "no test specified") thì `npm test`. Prompt kiến trúc bắt Tech Lead ghi mục
`## Worked Examples` (ví dụ số có đáp án) và prompt sinh code bắt mỗi ví dụ thành một test — nên test đỏ nghĩa là một
quy tắc nghiệp vụ tính sai, không chỉ là code lỗi.
Dò bằng nội dung chứ không khai cứng vì ở mode *Let TechLead Define* stack do Tech Lead chốt theo từng dự án, còn dự án khung Bosch luôn là
.NET + Angular — một danh sách cứng sẽ hoặc chạy `dotnet build` trong cây Node, hoặc bỏ sót hẳn frontend.

Ba kết luận, và **fail-open có chủ đích** ở hai trong ba:

| Kết luận | Khi nào | Hệ quả |
|---|---|---|
| `PASS` | mọi lệnh build và test exit 0, [chạy thử ứng dụng](#chạy-thử-ứng-dụng-vừa-sinh) không gãy | đi tiếp tới cổng duyệt |
| `FAIL` | một lệnh build/test (không phải lệnh cài) exit khác 0, hoặc ứng dụng chạy thử bị gãy | còn ngạch ⇒ enqueue `BuildFix`; hết ngạch ⇒ vẫn sang cổng duyệt, kèm mốc tiến độ nói rõ là còn đỏ — code đã sinh vẫn có giá trị và **người duyệt** là người quyết định |
| `SKIPPED` | không dò ra dự án nào build được, hoặc bước **cài phụ thuộc** hỏng (`npm install` trượt thường là mạng/registry) | đi tiếp như khi chưa có cổng |

Lý do của cột `SKIPPED`: một chốt chặn chỉ được phép chặn khi nó **thật sự đo được** cái gì đó. Bắt
Developer đi sửa một lỗi `npm install` là giao một việc nằm ngoài tầm với của nó. Khi bước cài hỏng, cổng thử thêm
`npm --version`: lệnh này cũng hỏng nghĩa là npm trên máy chủ hỏng hẳn (không phải mạng chập chờn), và báo cáo nói
đúng tên đó — thử lại không bao giờ hết, mọi dự án có frontend đều đi qua mà không được kiểm. Cùng tinh thần đó,
cổng lỗi vì lý do của CHÍNH NÓ (ngoại lệ không lường trước) chỉ ghi log rồi cho đi tiếp: một chốt chặn
tự làm gãy run thì tệ hơn là không có chốt — cả bước Implementation mất trắng vì một lỗi hạ tầng.

Ba đường ra của mỗi lượt chấm:

1. **`04_Implementation/build-report.md`** — báo cáo đầy đủ, là bằng chứng ở cổng duyệt và là chỗ task
   sửa lỗi đọc thêm.
2. **Đầu vào của task `BuildFix`** — cùng báo cáo đó; `BuildOutputDigest` rút phần đáng đọc (dòng có
   `error CS`/`error TS`/`npm ERR!`…, không có thì lấy phần đuôi) vì `CommandTools` giữ tới 100.000 ký
   tự mỗi luồng mà 95% là dòng tiến độ.
3. **Dòng `BUILD: PASS|FAIL|SKIPPED` nối vào `AgentTask.Output`** (`BuildVerdictParser`) — bước Tech Lead
   review nhận nó trong phần bàn giao. Khác `VERDICT:` của Tester ở một điểm quan trọng: dòng này do
   **chính app ghi** sau một tiến trình build thật, không phải lời tự khai của model.

### Chạy thử ứng dụng vừa sinh

Biên dịch được chưa nói lên ứng dụng dùng được: một app mở lên trắng trang vẫn `PASS`. Nên khi build và test đều xanh,
`GeneratedAppRuntimeVerifier` khởi động app thật, mở từng trang trên menu, rồi lái **đúng bộ kịch bản UAT mà bản POC đã
phải đạt** (`PocUatDriver.js` ở chế độ app).

- **Cách khởi động** do `AppLaunchPlan` dò (web .NET hoặc script `start` của Node), trên cổng trống của máy.
- **Mỗi kịch bản một bản sao** của app trong thư mục tạm, không kèm file database: app tự tạo lại dữ liệu mẫu, nên các
  kịch bản không làm bẩn dữ liệu của nhau và workspace không bị đụng tới. Ba bản chạy song song.
- **Chỉ `FAIL` khi đã đo được**: app tự thoát lúc khởi động, trang ném lỗi, hoặc một kịch bản gãy khi mọi thao tác trước
  đó đều làm được. Kịch bản máy chỉ chấm được phần đầu ghi là `ĐẠT MỘT PHẦN` và được đếm riêng ở dòng tóm tắt. Kết quả đỏ đi vào cùng chu trình `BuildFix`, cùng trần vòng.
- **`SKIPPED`** khi không kết luận được gì: không dò ra app web, dự án hai repo (khung Bosch: app chưa tự khởi
  động được hai phần cùng lúc), app đòi máy chủ database không có ở đây, máy không có trình duyệt, quá giờ. Khi đó kết luận của
  build giữ nguyên.
- Kết quả là khối `RUNTIME: PASS|FAIL|SKIPPED` trong cùng `build-report.md`. Tắt bằng `Commands:AppRuntimeCheck`.

**Bàn giao phải sống sót qua chu trình.** Cổng duyệt resolve input bằng *"output của task Completed mới
nhất trong run"*, nên sau một vòng sửa lỗi biên dịch thì task mới nhất là `BuildFix` — mà tóm tắt của
`BuildFix` chỉ kể các lỗi đã sửa. Để hai bước sau không mất phần mô tả sản phẩm (stack đã chọn, file
chính, cách cài & chạy — thứ `implementation.v1.md` hứa sẽ chuyển cho Tech Lead/Tester),
`ComposeBuildHandoffAsync` ghép ba mảnh theo thứ tự người đọc cần: tóm tắt bàn giao của bước
Implementation (đã bỏ khối báo cáo build CŨ qua `BuildVerdictParser.StripReport` — một `BUILD: FAIL` lỗi
thời nằm cạnh `BUILD: PASS` mới chỉ làm người đọc hoang mang) → tóm tắt vòng sửa → báo cáo của lượt chấm
vừa rồi.

> **Chu trình kết thúc thì phải trả `CurrentStage` về `Implementation`** (`ReturnToImplementationStage`).
> `BuildFix` không nằm trong `Steps` nên `DeliveryPipeline.Next(BuildFix)` trả `null`, và thiếu dòng đó
> thì run bị đánh **hoàn tất** ngay khi build xanh — mất sạch Review/Test/PR. Cùng cái bẫy mà chu trình
> BugFix né được nhờ luôn enqueue thẳng bước Testing.

## Chu trình tự sửa lỗi Testing ↔ BugFix (không cần cổng duyệt)

Tester **bắt buộc** chốt dòng máy-đọc-được `VERDICT: PASS` / `VERDICT: FAIL` cuối báo cáo (`TestVerdictParser` — khoan dung hoa/thường, `**bold**`, `:`/`=`; không rõ ⇒ coi như PASS).

```
Testing ──FAIL──► BugFix (Developer sửa) ──► Testing (kiểm lại) ──► ...
   │                                  (tối đa MaxBugFixAttempts = 3 vòng)
   └──PASS──► sang cổng duyệt bước kế (PullRequest)
```

Worker xử lý chu trình này trong `TryAdvanceTestFixCycleAsync` (set run về `Queued`, tự chạy tiếp — không chờ người). Số vòng đếm bằng số task `BugFix` trong run.

## Bước Pull Request

Developer chạy chuỗi `GitStatus` → `CreateBranch` → `GitCommit` → `OpenPullRequest` **cho TỪNG repo đích
của dự án** (mọi tool git đều nhận `repoPath`; danh sách repo do
`ProjectRepositoryLayout.BuildPromptBlock` nối vào prompt — xem
[workspace-and-poc.md](workspace-and-poc.md#repo-đích-của-dự-án)). Khung Bosch có hai repo ⇒ **hai Pull
Request**, cùng một tên nhánh để người review ghép lại được. Repo nào `GitStatus` sạch thì bỏ qua, không
tạo PR rỗng.

Với mỗi repo, `OpenPullRequest` push nhánh lên `origin` rồi:
- Dự án có Git token + remote là github.com ⇒ **tạo PR thật** qua GitHub REST API (`GitHubPullRequestPublisher`).
- Không ⇒ fallback trả **link compare** sẵn-mở-PR theo nhà cung cấp Git (GitHub/GitLab/Azure DevOps/Bitbucket — `PullRequestUrlBuilder`).
  Host không mang tên nhà cung cấp (ví dụ Bitbucket Server nội bộ của Bosch) ⇒ không suy ra được link, agent
  báo mở PR thủ công.

Cổng duyệt ngay trước bước này chặn khi còn repo chưa có Git URL (`ApproveStageResult.MissingGitUrls`).
Số URL phải điền suy từ Generation Mode, **không cố định**: khung Bosch cần cả Backend lẫn Frontend Git,
dự án không dùng khung Bosch chỉ cần Backend Git (một repo đích duy nhất).

### Tài khoản Git và nhánh đích của dự án

Không có cấu hình Git nào trong `appsettings.json`. Mọi thứ bước bàn giao cần nằm trên `Project`, nhập ở
popup **Config delivery** của Agent Dashboard (`UpdateDeliveryConfigUseCase`) cùng chỗ với hai Git URL, và
được gói thành `ProjectGitSettings` mà `AgentRunTaskHandler` trao cho cả `ProjectRepositorySeeder` lẫn
`GitTools.SetProjectGit` ở bước Implementation/Pull Request:

| Ô | Cột | Trống thì | Dùng ở |
|---|---|---|---|
| Nhánh đích | `GitBaseBranch` | `main` | base của PR, `baseBranch` agent truyền cho `CreateBranch` (in trong khối repo của prompt), nhánh đầu tiên khi repo phải `git init`. Form từ chối tên nhánh không an toàn (`ProjectGitSettings.IsValidBranchName`) |
| Git user name | `GitUsername` | `x-access-token` nếu có token | đăng nhập HTTPS — Bitbucket Server **bắt buộc** đúng user name, GitHub nhận bất kỳ |
| Git token | `GitAccessToken` (mã hóa AES) | dùng credential sẵn có của máy chủ (khóa SSH / credential helper) | `git clone` repo dự án, `git push`, và gọi GitHub API tạo PR |

Remote luôn là `origin` (`ProjectGitSettings.RemoteName` — chính seeder gắn nó, không có ai khác đặt tên).

> **Token không bao giờ đi vào đối số lệnh git** — đối số đi vào log gọi tool, và một token nằm trong log là
> một token đã lộ. Nó đi qua **biến môi trường của đúng tiến trình git đó**: `ProjectGitSettings.CredentialEnvironment`
> khai một credential helper bằng `GIT_CONFIG_COUNT/KEY/VALUE` (xoá helper của máy chủ trước, để tài khoản
> đã lưu trên máy không thắng), helper đọc lại username/token từ `ICOGEN_GIT_USERNAME`/`ICOGEN_GIT_TOKEN`
> và chỉ trả lời thao tác `get` nên không ghi gì xuống đĩa. Cần git ≥ 2.31; git cũ bỏ qua các biến này và lùi
> về credential của máy chủ. `CommandTools.RunArgs`/`GitCli.RunAsync` nhận các biến này qua tham số
> `environment` — không phải tham số model gửi được. Không có credential nào thì `git push` fail ngay với lý
> do rõ ràng (`GIT_TERMINAL_PROMPT=0` chặn git ngồi chờ nhập mật khẩu tới lúc chạm timeout).

## Vòng đời một AgentTask

```
Queued ──worker nhặt──► Running ──xong──► Completed
                          │                └► (còn bước kế? run = WaitingForHuman : run = Completed)
                          ├─lỗi──► Failed (run Failed; RetryWorkflow enqueue lại)
                          ├─hết hạn mức model (429)──► Queued, tự chạy tiếp khi hạn mức mở lại
                          └─app restart──► DbInitializer re-queue (Attempt++ trước đó; quá 3 lần ⇒ Failed)
```

### Hết hạn mức model thì đợi, không hỏng

Lỗi 429 không có gì để sửa, chỉ phải đợi. `AgentTaskWorker.TryPauseForQuotaAsync` trả task về `Queued` và không nhặt lại
trước giờ hẹn; feed tiến độ ghi giờ chạy tiếp. Giờ hẹn do `LlmQuotaPause` đọc từ thông báo lỗi ("resets 2:30pm"), không có thì
5 phút. Nó chỉ đọc câu báo lỗi, không đọc stack trace, và 429 phải là mã HTTP: "dòng 429" của một lỗi code là lỗi thật. Phải đợi quá 6 giờ, hoặc đã đợi 6 lần, thì task `Failed` như mọi lỗi khác. Lượt chạy tiếp dùng checkpoint dưới đây.
Giờ hẹn chỉ nằm trong bộ nhớ: app restart thì task được nhặt ngay, gặp lại 429 thì hẹn lại.

### Thử lại là chạy tiếp: checkpoint của lượt agent

Một task quay lại `Queued` bằng hai đường — người dùng bấm **Thử lại** sau khi nó `Failed`, hoặc
`DbInitializer` re-queue task `Running` mồ côi sau khi app restart. Ở cả hai, lượt agent **chạy tiếp
đúng bước bị hỏng** thay vì dựng lại từ đầu.

**Vì sao.** Sản phẩm của các bước đã xong luôn nằm trên đĩa (mỗi tool ghi thẳng ra workspace); thứ mất
khi lượt chạy chết là *hội thoại* agent ↔ model ↔ tool, vốn chỉ sống trong RAM. Ca điển hình: bước POC
chạm hạn mức model ở bước 10/27, bấm Thử lại thì bản demo bị ghi đè về template và 9 bước kia phải trả
tiền lần hai.

**Cơ chế.** `AgentRunService` ghi hội thoại vào bảng `AgentRunCheckpoints` (một dòng mỗi task) quanh
mỗi lời gọi model — chi tiết ở [agents-and-tools.md](agents-and-tools.md#checkpoint-bền-của-lượt-agent).
`AgentRunTaskHandler` hỏi `AgentRunCheckpointStore.TryLoadAsync(task.Id)` **một lần** trước mọi khâu chuẩn
bị, và kết quả đó quyết định cả lượt:

| | Lượt mới (không có checkpoint) | Chạy tiếp (có checkpoint) |
|---|---|---|
| Đầu vào của agent | prompt của bước | hội thoại đã khôi phục (mang sẵn prompt gốc) |
| Ngân sách bước | `MaxSteps` | `MaxSteps` **trừ** số bước đã tiêu — ngân sách là của task, không phải của mỗi lần thử |
| Bước POC: ghi đè `poc-demo.html` về template | có | **không** — các màn hình đã dựng nằm trong file đó |
| Bước POC: sinh lại bộ UAT | chỉ khi spec đã đổi (xem dưới) | **không** — dùng lại bộ cũ, hội thoại được viết theo nó |

Dòng tiến độ đầu tiên của lượt chạy tiếp nói rõ: *"Chạy tiếp lần thử trước: giữ nguyên N bước đã xong,
tiếp tục từ bước N+1."*

**Khi nào KHÔNG chạy tiếp** (lần thử lại là một lượt mới hoàn toàn):

- Lượt trước chết ngay lời gọi model **đầu tiên** — chưa có bước nào để giữ.
- Lượt trước cạn **trần cứng** số bước mà không ra kết quả — worker tự bỏ checkpoint, vì chạy tiếp hội
  thoại đó chỉ lặp lại đúng ngõ cụt (không còn bước nào để cấp).
- Người dùng bấm **Run from scratch** (trang Requirements: *Chạy lại từ đầu*). Đây là lối thoát cho ca *chính hội thoại đã ghi* là thứ làm lời
  gọi hỏng (vd dài quá context window của model): chạy tiếp sẽ hỏng mãi ở cùng một chỗ.
- Task **chỉnh sửa** ("Request revision") là một `AgentTask` mới ⇒ không bao giờ thừa hưởng checkpoint
  của vòng trước.
- Checkpoint không đọc lại được ⇒ bị xoá, chạy lại từ đầu.

**Lượt mới vẫn dùng lại bộ UAT nếu spec không đổi.** `uat-scenarios.json` mang `SpecFingerprint` — SHA-256
của AI Design Spec + template `uat-scenarios.v1.md` đã sinh ra nó. Lượt dựng mới gọi
`UatScenarioService.IsCurrentAsync` trước: khớp thì bỏ qua lượt sinh (feed: *"Reusing the acceptance (UAT)
scenarios generated earlier…"*), lệch — spec mới, prompt đổi ở Prompt Studio, hoặc file cũ chưa có trường này —
thì sinh lại như trước. Vì sao: spec là đầu vào duy nhất của bộ UAT, và ca điển hình của "lượt mới trên đúng
spec cũ" là Thử lại sau khi lần trước chết ngay lời gọi model đầu tiên — sinh lại tốn ~1,5 phút và có thể ra
một bộ khác. Hệ quả: **Run from scratch** dựng lại POC nhưng giữ nguyên bộ UAT; muốn bộ UAT mới thì phải đổi
spec (hoặc prompt sinh UAT).

Checkpoint bị xoá khi task `Completed` (sau khi trạng thái đó đã lưu) và xoá theo task (cascade).

**Giới hạn đã biết.**

- Chỉ **vòng lặp agent** có checkpoint. Các bước không đi qua nó — `RequirementAnalysis`, `AiDesignSpec`,
  `TechnicalDocs` — là vài lời gọi model độc lập, không tích luỹ hội thoại;
  thử lại vẫn chạy lại cả bước.
- App chết **giữa lúc một tool đang chạy** thì không ai biết tool đó đã kịp ghi ra đĩa chưa. Lượt chạy
  tiếp không đoán: lời gọi còn treo nhận kết quả *"không rõ kết quả — hãy kiểm tra trạng thái thật trước
  khi gọi lại"* để model tự soát (xem `AgentRunCheckpointStore.InterruptedToolResult`).
- Người ta hay **đổi model** của agent ngay sau khi chạm hạn mức. Chạy tiếp bằng model khác vẫn được:
  phần suy luận ẩn (mang chữ ký của model đã sinh ra nó) bị gỡ khỏi hội thoại trước khi gửi.

UI gọi đúng tên việc sắp làm: `GetWorkflowStatusQuery` trả `ResumableSteps`, và khi nó > 0 thì nút chính
đổi thành **"↻ Resume (keep N agent turns done)"** và nút phụ **Run from scratch** ở Agent Dashboard; trang Requirements
(tiếng Việt) hiện cùng hai nút là "↻ Chạy tiếp từ bước N" / "Chạy lại từ đầu", kèm dòng "Đã giữ lại N bước…".

---

## Kịch bản nghiệm thu (UAT) là ĐÍCH của bước POC, không phải phụ lục
`UatScenarioService` sinh bộ kịch bản từ AI Design Spec **TRƯỚC** khi Developer dựng POC (trước đây
sinh sau, chỉ để người đọc). Cùng một bộ kịch bản phục vụ hai phía: với người dùng nó là **hướng dẫn
sử dụng** cạnh bản demo ở trang POC Review (xem [workspace-and-poc.md](workspace-and-poc.md)), với máy
nó là **cổng**:
- Bộ kịch bản được nối vào prompt POC (`BuildPromptBlock`) — agent biết trước mình sẽ bị nghiệm thu
  bằng đường đi nào: dưới mỗi bước in dòng `máy làm: …` (kế hoạch thao tác của bước, xem dưới) để agent
  đặt đúng nhãn nút, nhãn ô nhập mà máy sẽ bấm/gõ.
- **Mỗi bước có hai mặt: câu chữ cho người (`Steps`) và KẾ HOẠCH THAO TÁC cho máy (`StepActions`)**, do
  cùng một lượt BA sinh ra (`uat-scenarios.v1.md` trả mỗi bước là `{ text, actions }`). Sáu loại thao tác,
  không gắn với nghiệp vụ nào (`UatActionKind`): `role` (chọn vai ở VIEW AS), `open` (mở màn trên menu),
  `click` (nút/tab/liên kết hoặc dòng mang chữ định danh), `fill` (gõ giá trị vào ô có nhãn), `select`
  (chọn ở ô chọn/nhóm lựa chọn), `check` (chỉ nhìn). Vì sao: trước đây máy phải ĐOÁN ý định từ câu tiếng
  Việt và mỗi bước chỉ bấm một nút — câu "Mở 'Danh sách' và bấm dòng X" chỉ được làm vế đầu, câu "Nhập Tên
  là 'ABC'" bị tìm như một nút tên "ABC". Ca thật: hai kịch bản của một POC chạy đúng bị chấm gãy, cổng mở
  hai vòng tự sửa (33 lời gọi model, ~4 triệu token) và agent "sửa" bằng cách thêm nút giả mang đúng chữ
  máy tìm. Lưu: `Steps` giữ là mảng chuỗi (mọi chỗ đọc cũ dùng nó), `StepActions` song song theo chỉ số —
  `UatScenarioService.Sanitize` lọc theo CẶP và bỏ hẳn kế hoạch nếu số lượng lệch (kế hoạch lệch bước nguy
  hiểm hơn không có kế hoạch). Bộ kịch bản cũ không có kế hoạch vẫn đọc được — lượt lái lùi về đoán theo câu.
- **Bước ngoài phần mềm** (ký giấy, gọi điện…): prompt sinh UAT cho nó `actions: []`, và trong một kịch bản
  có kế hoạch, kế hoạch rỗng nghĩa đúng là thế (`UatScenario.IsOffAppStep`) — **không** phải "bộ cũ". Lượt lái
  bỏ qua bước đó (trang không đổi gì), `PocUatAnchors` không đòi neo cho nó, khối prompt in nó kèm chữ
  "việc ngoài phần mềm, không neo", và hướng dẫn sử dụng ở POC Review hiện nó là dòng không bấm được
  "(outside the app)". Vì sao: trước đây kế hoạch rỗng rơi về đoán theo câu, và đoán khớp NGƯỢC — câu "Nhân
  viên, HoD phòng HR… ký lên bản in giấy" khớp trúng mục «HoD» ở VIEW AS, máy đổi vai, bước sau báo thiếu
  nút «Mark Signed» (đúng spec chỉ HR thấy). Ca thật JD Library 2: cổng mở hai vòng tự sửa (17 lời gọi
  model, ~9 phút) cho một POC không có lỗi, agent còn phải gắn neo lên một dòng ghi chú cho đủ thủ tục.
- `PocUatCoverage` đối chiếu máy móc: mỗi kịch bản phải có một mục cùng tiêu đề trong
  `window.pocScenarios()` và mục đó phải PASS. Lý do tồn tại: mọi assertion runtime khác đều do
  CHÍNH agent dựng POC viết ra, nên nó pass đúng những gì nó đã hiểu — kể cả khi hiểu sai.
- `PlaywrightPocRuntimeChecker` còn **lái thật** HẾT bộ kịch bản (mỗi kịch bản một lần tải trang sạch),
  làm đúng kế hoạch thao tác của từng bước — chi tiết bộ lái ở
  [workspace-and-poc.md](workspace-and-poc.md). Chỉ kết luận hai khuyết tật không thể chối cãi — thứ cần
  thao tác không có trên POC, và bấm mà màn hình không phản ứng gì — và **chỉ khi mọi thao tác trước đó đều
  đã làm được** (`UatScenarioDrive`): máy không làm được một thao tác thì trang có thể không ở trạng thái
  kịch bản giả định, từ đó máy chạy thử nốt nhưng không chấm.
- **Một kịch bản gãy = một issue.** Runtime (`PocRuntimeChecker`) chỉ trả **sự kiện** — dòng
  PASS/FAIL của `pocScenarios()` và kết quả lái thật — không tự sinh issue cho chúng; `PocUatCoverage.Check`
  là nơi duy nhất kết luận. Nó gộp mọi tầng gãy của **cùng một kịch bản UAT** (không có mục / mục FAIL
  trong `pocScenarios()`, và bấm thử không được) thành **một** issue, rồi thêm một issue cho mỗi luồng
  end-to-end **ngoài** bộ UAT đang FAIL. Lý do: một kịch bản hỏng thường hỏng ở cả hai tầng, mỗi tầng tự
  báo thì một chỗ gãy thành 2–3 "điểm chưa đạt" — số đếm trên POC Review và bảng so sánh biến thể phồng
  lên, và hai bản demo gãy cùng một kịch bản lệch nhau chỉ vì bản kia còn bấm được nút. Hàm
  `pocScenarios()` chưa định nghĩa ⇒ một issue tĩnh cho cả bộ, không lặp "thiếu mục" theo từng kịch bản.
- **Các kịch bản được lái song song**, mỗi kịch bản một ngữ cảnh trình duyệt riêng, nên không thấy dữ liệu của nhau.
- **Bộ UAT là điều kiện để bản demo tới tay người dùng** — xem
  [Cổng kịch bản nghiệm thu](#cổng-kịch-bản-nghiệm-thu-poc-chỉ-tới-tay-người-dùng-khi-bộ-uat-đạt).
- `PocCrossScreenConsistency` bắt lớp lỗi mà mọi cổng khác mù vì cổng nào cũng xét từng màn riêng:
  cùng một bản ghi hiện ở hai màn với con số/trạng thái khác nhau. Chỉ so khoá **duy nhất trong từng
  bảng** để "một khách hàng có nhiều đơn" không thành báo động giả. Cột tên chung chung ("Status", "Type", "Date"…)
  chỉ được so khi hai bảng nói về cùng một đối tượng (bảng này chứa trọn cột của bảng kia, hoặc hai cột có chung ít nhất
  một giá trị): trạng thái công nhân và trạng thái chứng chỉ cùng khoá mã công nhân nhưng là hai chuyện khác nhau.
- **Số TỔNG HỢP của dashboard thì `PocCrossScreenConsistency` mù** — dòng "Ford" của bảng trễ hạn theo
  khách và các dòng claim của danh sách không chung khoá nào (ca thật: dashboard ghi Ford 1 claim trễ, danh
  sách có nhiều claim Ford trễ 19–31 ngày, self-test vẫn 33/33 PASS). So tổng hợp tất định thì phải đoán
  ngữ nghĩa cột ("Late" lọc theo gì?) nên dễ báo động giả. Thay vào đó POC phải tự chứng minh:
  `PocAudit.CheckDashboardReconciliation` báo ISSUE khi spec có màn `Pattern: dashboard` mà script không
  có mục `'DASH-n'` nào — mục đó nằm trong `pocSelfTest()`, ĐỌC số dashboard đang hiển thị và so với số
  đếm lại từ mảng bản ghi của màn danh sách (luật ở mục dashboard của `poc-preview.v1.md`); runtime chạy
  nó như mọi rule nên lệch là FAIL.
- **Người nghiệm thu thấy cả lỗi giao diện và lệch số**, không chỉ kịch bản: dòng Visual QA của tab "Máy
  đã tự kiểm" tô đỏ và đếm `VisualIssues` (issue FAILING — bảng cắt cột, màn trống, mobile vỡ) thay vì chỉ
  đếm `VisualWarnings`, và cảnh báo của hộp "Approve POC" (`data-check-failing`) cộng thêm
  `VisualIssues` + `CrossScreenIssues`. Chỉ cảnh báo, không chặn; `PocUatGate` vẫn chỉ chặn trên kịch bản.

### Cổng kịch bản nghiệm thu: POC chỉ tới tay người dùng khi bộ UAT đạt

Lượt agent dựng (hoặc sửa) POC xong **chưa** đủ để mở cổng duyệt. `AgentRunTaskHandler.EnforcePocUatGateAsync`
gọi `PocUatGate` ngay sau lượt agent, TRƯỚC khi task được đánh `Completed`:

```
lượt agent POC xong ──► AUDIT CHỐT ──còn kịch bản UAT gãy──► vòng tự sửa (Developer) ──► AUDIT CHỐT ──► …
                           │                                    (tối đa MaxPocUatFixRounds = 2 vòng)
                           └──mọi kịch bản đạt / không đo được──► chụp bản demo ► cổng duyệt POC
```

- **Vì sao là code chứ không phải prompt.** Prompt POC đã bảo agent tự audit–sửa tới 3 vòng, nhưng cho phép
  nó dừng khi "vòng cuối vẫn còn issue không xử lý được" — và câu trả lời cuối của agent từng là thứ duy nhất
  quyết định bản demo đi tiếp. Người dùng mở POC Review, bấm thử một kịch bản trong hướng dẫn sử dụng, thấy
  gãy, ghim ghi chú, chờ một vòng sửa — cho một lỗi máy đã biết từ trước khi họ mở trang.
- **Audit chốt do cổng gọi** (`PocTools.AuditPocForGateAsync` — cùng lượt audit với tool
  `AuditPocContent`, trả bản chụp có cấu trúc thay vì báo cáo chữ), không tin lần audit cuối của agent: agent
  có thể sửa tiếp sau lần đó, hoặc không audit.
- **Thước là `PocVerificationSummary.UatIssues`** (`PocUatCoverage.CheckUat`) **cộng lỗi JS ngay lúc tải
  trang** (`PocJsErrors.IsPageLoadError` — dòng `[(tải trang)] …` của tầng runtime, đứng đầu danh sách gửi vòng
  sửa): đúng bộ UAT, mỗi kịch bản gãy một dòng gộp mọi tầng gãy. Lỗi tải trang chặn kể cả khi mọi kịch bản
  đạt — script chết ở lần render đầu thì các màn dựng sau chỗ đó trống, và người mở demo gặp nó trước mọi
  kịch bản. Luồng end-to-end agent tự đặt thêm **không** chặn — người dùng không bao giờ thấy chúng; chúng
  vẫn nằm trong báo cáo cho agent và trong "điểm chưa đạt".
- **Lỗi JS gộp theo nội dung, bỏ qua nhãn màn hình**: lượt lái UAT tải lại trang ở mỗi kịch bản nên cùng
  một lỗi lúc tải trang bị ghi dưới nhãn `[UAT: …]` của từng kịch bản; `PocJsErrors.WithoutScreen` gộp chúng
  về một dòng (dưới nhãn của lần đầu), để số issue trên nút "Technical details" đếm lỗi chứ không đếm lần tải.
- **Vòng tự sửa chạy NGAY TRONG task POC**, không enqueue task mới: nó không phải một bước người duyệt được
  hỏi tới, và **không tiêu lượt "Request revision"** của người dùng (`MaxRevisionRounds` đếm task có
  `RevisionFeedback`). Prompt = prompt POC gốc + bộ UAT + quy ước trình bày + khối
  `Developer/poc-uat-fix.v1.md` (danh sách kịch bản gãy) — không phải khối revision, vì đây là máy báo chứ
  không phải người duyệt nhận xét. Đủ tool (như vòng chỉnh sửa: model của lượt mới không nhớ bản demo nên phải
  đọc được nó), không checkpoint (sản phẩm nằm trên đĩa). `PocUatFixMaxSteps = 12` là **trần cứng** của một
  vòng (`AgentRunOverrides.AutoContinue = false`): vòng kế được mở với báo cáo audit MỚI — đó mới là "làm
  tiếp" đúng nghĩa, còn kéo dài vòng đang lạc hướng tới gấp ba số bước (hành vi mặc định của
  `AgentRunService`) chỉ đốt token. Cạn bước thì lượt salvage chốt danh sách đối chiếu như mọi lượt khác.
- **Áp cho mọi lượt POC**: dựng mới, chạy tiếp, và cả vòng "Request revision" — bản vá theo ghi chú có thể
  làm gãy kịch bản đang đạt. Bản chụp POC (`PocSnapshots`) và đóng vòng ghi chú chạy SAU cổng, trên bản demo
  đã qua cổng.
- **Hết ngạch thì KHÔNG hủy run** — cùng luật với [cổng biên dịch](#cổng-biên-dịch-implementation--buildfix):
  bản demo vẫn sang cổng duyệt, kèm mốc "error" trên feed và mục "Cổng kịch bản nghiệm thu (UAT)" trong bàn
  giao liệt kê các kịch bản còn gãy (tab "Automated checks" của POC Review cũng hiện chúng). Hộp xác nhận
  "Approve POC" ở POC Review cũng nói trước số mục còn đỏ theo đúng thước này (chỉ cảnh báo, không chặn). Vòng sửa hỏng (model
  lỗi, hết ngân sách) ⇒ dừng tự sửa nhưng vẫn chấm lại một lần.
- **Fail-open khi không đo được**: chưa có bản demo, dự án không có bộ UAT, hoặc trình duyệt headless không chạy
  (`RuntimeRan = false`) ⇒ bỏ qua cổng, không mở vòng sửa mù. Audit tự hỏng cũng vậy — cổng hỏng khác demo hỏng.
- Biến thể "Try another model" (`PocVariantRunner`) **không** chạy cổng này: bảng so sánh đo cái model tự dựng ra.

**Không có câu nghiệm thu (Acceptance Criteria) ở giai đoạn POC — cố ý.** Product Brief không có dòng
"Hoàn thành khi", AI Design Spec không có mục Acceptance Criteria, và bộ kịch bản không trỏ về AC nào.
POC là một file HTML không backend, nên một phần lớn các câu nghiệm thu (gửi email, đồng bộ hệ thống
khác, job định kỳ) không thể đúng trên nó; bắt người dùng "nghiệm thu" những câu đó trên bản demo chỉ
gây hiểu nhầm. Thứ người dùng cần ở bước này là **thấy ứng dụng dùng thế nào** — nên bộ kịch bản được
viết như buổi BA demo (mỗi kịch bản là một việc, xếp theo trình tự dùng thật). Tiêu chí nghiệm thu thuộc
về tài liệu kỹ thuật sinh SAU khi POC được duyệt (User Stories/SRS có mục Acceptance Criteria riêng).

---

---

## Sơ đồ luồng

### Delivery pipeline có gate duyệt

Pipeline delivery được khai báo tập trung trong `DeliveryPipeline`:

```mermaid
flowchart LR
    A[POC Preview] --> G1{Gate}
    G1 --> B[Technical Docs]
    B --> G2{Gate}
    G2 --> C[Architecture Design]
    C --> G3{Gate}
    G3 --> D[Implementation]
    D --> G4{Gate}
    G4 --> E[Code Review]
    E --> G5{Gate}
    G5 --> F[Testing]
    F --> G6{Gate nếu PASS/không FAIL}
    G6 --> H[Pull Request]
    H --> Done[Completed]
```

Mỗi bước tuyến tính có pattern:

```mermaid
stateDiagram-v2
    [*] --> QueuedTask
    QueuedTask --> Running
    Running --> CompletedTask
    CompletedTask --> WaitingForHuman: còn bước kế
    WaitingForHuman --> NextQueuedTask: Approve stage
    WaitingForHuman --> RevisionQueued: Request revision
    WaitingForHuman --> Rejected: Reject stage
    RevisionQueued --> Running
    NextQueuedTask --> Running
```

### Request revision tại gate

```mermaid
sequenceDiagram
    autonumber
    participant Reviewer as TeamDev/User
    participant UC as RequestStageRevisionUseCase
    participant DB as DB
    participant W as AgentTaskWorker
    participant Agent as Agent

    Reviewer->>UC: nhập feedback cần chỉnh (cổng POC: Send note ở POC Review)
    UC->>DB: kiểm tra số vòng revision của stage
    UC->>DB: tạo AgentTask cùng Type/Stage, RevisionFeedback != null
    UC->>DB: set WorkflowRun Queued
    W->>DB: poll revision task
    W->>Agent: prompt gồm input + revision feedback + previous output
    Agent-->>W: sản phẩm đã sửa
    W->>DB: completed, quay lại WaitingForHuman
```

Giới hạn mặc định: tối đa 3 vòng revision cho mỗi bước để tránh đốt token vô hạn.

### Testing và BugFix loop tự động

```mermaid
flowchart TD
    A[Testing task completed] --> B{Parse verdict}
    B -- PASS / Unknown --> C[Đi tiếp gate tuyến tính]
    B -- FAIL --> D{BugFix attempts < 3?}
    D -- Có --> E[Enqueue BugFix cho Developer]
    E --> F[BugFix completed]
    F --> G[Enqueue Testing lại]
    G --> A
    D -- Không --> H[Complete run với báo cáo còn lỗi]
```

Điểm khác với các stage khác: Testing↔BugFix là chu trình tự động, không chờ gate giữa BugFix và retest.

### Pull Request

```mermaid
sequenceDiagram
    autonumber
    participant W as AgentTaskWorker
    participant Seed as ProjectRepositorySeeder
    participant Dev as Developer Agent
    participant Tools as GitTools
    participant Git as Repo cua du an
    participant GH as GitHub API optional
    participant DB as DB

    W->>Seed: dam bao moi repo dich co .git + remote du an
    W->>Dev: task PullRequest + danh sach repo phai ban giao
    loop moi repo dich (Bosch = backend + frontend)
        Dev->>Tools: GitStatus/CreateBranch/GitCommit/OpenPullRequest (repoPath)
        Tools->>Git: commit + push branch
        alt GitHub token configured and remote is github.com
            Tools->>GH: create PR via REST API
            GH-->>Tools: PR URL
        else fallback
            Tools-->>Dev: compare URL
        end
    end
    Dev-->>W: PR/compare link cua tung repo
    W->>DB: task completed, run completed
```
