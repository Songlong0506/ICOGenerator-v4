# Agent & hệ thống Tool

## Vòng lặp agent — `AgentRunService.RunAsync`

`AgentRunService.RunAsync` chạy agent trên **Microsoft Agent Framework (`Microsoft.Agents.AI`)**: một
`ChatClientAgent` + `AgentSession` **tự lo vòng lặp ReAct** (gọi model → gọi tool → lặp), nên
`AgentRunService` **không có vòng `for` tự viết**. Tool được quảng bá qua tham số `tools` của OpenAI,
schema sinh bằng `AIFunctionFactory` từ chữ ký method.

Ngân sách bước đếm trên **số lời gọi model thật** (`PhaseStepBudget`, đọc `ModelCallLoggingChatClient.StepCount`),
trong **ba pha** trên cùng một `AgentSession`:

1. Chạy trong ngân sách kỳ vọng (`MaxSteps` của bước pipeline).
2. Chưa xong ⇒ nhắc "hoàn tất nốt", cấp thêm tới trần cứng (`maxSteps × AutoContinueFactor`). Caller tự có
   vòng lặp ngoài chấm lại sau mỗi lượt tắt pha này bằng `AgentRunOverrides.AutoContinue = false` — khi đó
   `maxSteps` là trần cứng (vòng tự sửa của [cổng UAT](delivery-pipeline.md#cổng-kịch-bản-nghiệm-thu-poc-chỉ-tới-tay-người-dùng-khi-bộ-uat-đạt)).
3. Vẫn chưa xong ⇒ một lượt **salvage** không-tool để chốt kết quả theo định dạng của nhiệm vụ (file đã nằm
   trên đĩa) thay vì fail trắng.

**Bước cuối của ngân sách được chạy trọn rồi vòng lặp DỪNG** — không có thêm lời gọi model nào. Bước đó
model nhận tool như mọi bước; tool nó xin được thực thi; sau lời gọi tool CUỐI của lô, `PhaseStepBudget`
đặt `FunctionInvocationContext.Terminate` (qua hook `FunctionInvokingChatClient.FunctionInvoker`). Hội thoại
kết thúc bằng kết quả tool, pha kế chỉ việc nối lời nhắc. Vì sao không dùng thẳng
`MaximumIterationsPerRequest` như trước: chạm trần đó thì framework **gỡ hết tool khỏi lời gọi cuối**
(`PrepareOptionsForLastIteration`) — một lời gọi trọn giá (ca thật: >100k token prompt) chỉ để nhận câu trả
lời bị ép không-tool; model đang làm dở nên viết lời gọi tool thành chữ, pha kế vứt câu đó đi. Trần của
framework nay chỉ còn là lưới an toàn (ngân sách + 2, cho trường hợp model xin một tool không tồn tại nên
hook không được gọi).

Quy ước phát hiện "đã hội tụ": **model tự kết thúc pha** (trả lời không xin tool) — kể cả khi câu trả lời
đó rơi đúng vào bước cuối của ngân sách. Pha bị cắt (hoặc chạm lưới an toàn) là đang làm dở.

Lượt salvage phải không-tool THẬT: `ChatClientAgent` gộp tool của lượt chạy vào tool mặc định của agent,
nên `Tools = []` ở run options không gỡ được gì. Tool được gỡ ở `PhaseToolGate` — tầng ngay dưới vòng lặp,
bật khi pha là pha không-tool.

Nếu một pha vẫn để lại lời gọi tool chưa chạy (lưới an toàn của framework), trước khi gửi lời nhắc của
pha kế `RunAsync` **trả lời các lời gọi đó** bằng `AgentRunService.SkippedToolResult` ("chưa chạy — gọi lại
nếu vẫn cần"): một lời gọi tool không có kết quả làm endpoint chặt chẽ từ chối cả request, còn endpoint dễ
dãi thì để model tưởng tool đã chạy.

Bàn giao cuối (text `RunAsync` trả về) **không** ghi vào `AgentConversations`: bảng đó là hội thoại người
dùng ↔ BA — trang Requirements hiện nó thành bubble chat và các reader transcript của BA đọc nó làm ngữ
cảnh. Bàn giao của agent delivery là báo cáo kỹ thuật cho đội Dev; caller (`AgentRunTaskHandler`) giữ nó ở
`AgentTask.Output`, đọc ở Agent Dashboard. Các dự án cũ còn những dòng bàn giao đã ghi trước đây —
`GetRequirementWorkspaceQuery` chỉ nạp lượt của vai `BusinessAnalyst` nên chúng không hiện trên khung chat.

### Checkpoint bền của lượt agent

Tham số `checkpoint` (`AgentRunCheckpointScope(TaskId, ResumeFrom)`) bật việc ghi hội thoại ra DB để một
lượt chết giữa chừng **chạy tiếp được**. Chỉ `AgentRunTaskHandler` (đường chung của `AgentTaskWorker`) truyền nó; không truyền ⇒ không ghi gì
(biến thể POC, mọi caller khác). Vì sao cần và worker dùng nó thế nào: xem
[delivery-pipeline.md](delivery-pipeline.md#thử-lại-là-chạy-tiếp-checkpoint-của-lượt-agent).

- **Ghi** là việc của `CheckpointingChatClient`, một middleware đứng ngay dưới
  `FunctionInvokingChatClient` — ở đó nó thấy đúng danh sách message vòng lặp sắp gửi, tức mọi bước đã
  xong kèm kết quả tool. Hai mốc mỗi bước: **trước lời gọi model** (lời gọi hỏng ⇒ checkpoint khớp tuyệt
  đối với đĩa) và **sau khi model trả lời có gọi tool** (app chết trong lúc tool chạy ⇒ lượt chạy tiếp
  biết có lời gọi còn treo). Lượt trả lời cuối không gọi tool thì không ghi: hội thoại kết thúc bằng lời
  assistant không có gì để chạy tiếp.
- **Lưu** qua `AgentRunCheckpointStore` (bảng `AgentRunCheckpoints`, một dòng mỗi task, ghi đè). Store
  luôn mở **DbContext riêng** — checkpoint phải ghi được cả khi context của lượt chạy đang dở hay đã
  hỏng — và ghi **fail-open**: mỗi lần ghi là một bản chụp đầy đủ nên lần sau tự vá, còn ném lỗi ra thì
  một trục trặc DB thoáng qua giết luôn lượt chạy nó sinh ra để bảo vệ. Hội thoại được serialize bằng
  `AIJsonUtilities.DefaultOptions` và mã hoá at rest.
- **Chạy tiếp**: `ResumeFrom` có ⇒ đầu vào pha 1 là hội thoại đã khôi phục thay cho `userMessage`, ngân
  sách pha là phần còn lại (`maxSteps − số bước đã tiêu`; đã vượt `maxSteps` thì vào thẳng pha
  auto-continue với phần trần cứng còn lại), và bộ đếm bước bắt đầu từ số đã tiêu
  (`ModelCallOptions.StartStep`) nên tiến độ và call log đánh số liền mạch.

System prompt của run do `AgentPromptBuilder.BuildNative` dựng từ `Shared/tool-agent-native.v1.md`:
`{{instruction}}` là `Prompts/{RoleKey}/instruction.md`, còn `{{learnedChecklist}}` là các bài học vai
này đã rút từ **nhận xét của người duyệt ở những dự án trước** (`ChecklistNoteStore`, bucket chung — xem
[delivery-pipeline.md](delivery-pipeline.md#học-từ-nhận-xét-ở-cổng-duyệt)). Checklist đọc **một lần** đầu
`RunAsync` và dùng cho cả lượt chính lẫn lượt salvage; vai chưa học được gì ⇒ khối biến mất hoàn toàn
chứ không để lại tiêu đề rỗng.

**Ghi đè cho một lượt** (`AgentRunOverrides`, tham số cuối của `RunAsync`): model, gốc workspace (đường dẫn
tuyệt đối), nhãn `Purpose` của call log, và tập tool được quảng bá. Tồn tại vì
model của agent là cấu hình dùng chung mọi dự án — đổi nó để thử là đổi luôn cho các dự án đang chạy. Người
dùng duy nhất hiện nay là biến thể POC thử model ([workspace-and-poc.md](workspace-and-poc.md#thử-model-khác-cho-developer-biến-thể-poc));
không truyền ⇒ hành vi y như trước.

### Cross-cutting concerns là middleware, không nằm trong vòng lặp

- `ModelCallLoggingChatClient` (`DelegatingChatClient`): mỗi lần gọi model → hỏi cầu dao ngân sách, đặt
  deadline, tính trần completion-token, **dựng `LlmCallResult` + map lỗi API/timeout**, log
  request/response vào DB (`IModelCallLogger` → `AgentModelCallLogs`), đẩy progress "thinking" theo bước,
  và (khi `ModelCallOptions.ThrowOnFailure`) biến một lời gọi lỗi thành lỗi kết thúc run. (Token live do
  orchestrator đẩy từ `RunStreamingAsync` nên không emit ở đây để khỏi lặp.) **Đây là middleware dùng
  chung** cho cả ba đường gọi model — agent, chat thuần của BA (`LlmClient`) và eval
  (`EvalRunnerService`) — nên deadline/token-cap/log/dựng-result không bị viết lặp ba nơi. Các núm vặn
  khác nhau giữa ba đường nằm trong record `ModelCallOptions` (xem [llm-and-prompts.md](llm-and-prompts.md#giải-phẫu-servicesllm-một-trách-nhiệm-một-file)).
- `CheckpointingChatClient` (`DelegatingChatClient`, chỉ có mặt khi lượt chạy bật checkpoint): ghi hội
  thoại quanh mỗi lời gọi model — xem [Checkpoint bền của lượt agent](#checkpoint-bền-của-lượt-agent).
- `InvokerBackedAIFunction` (`DelegatingAIFunction`): bọc mỗi tool — schema/tên **và cả bind args +
  invoke** đều do `AIFunctionFactory` lo (wrapper gọi thẳng `base.InvokeCoreAsync`, không tự bind/reflect
  nữa); wrapper chỉ **chồng thêm** các mối quan tâm của app: report tiến độ, `ToolPolicyService` (policy
  theo agent), `IToolExecutionLogger` (log), và chốt chặn `ToolArgumentValidator`: call thiếu đối số bắt
  buộc (args bị cắt do `finish_reason=length` hay không gộp được) bị **từ chối** và trả observation yêu
  cầu model gọi lại — thay vì bind null rồi làm hỏng dữ liệu âm thầm (vd `SetPocContent` không có `content`).

> **Lịch sử:** trước đây còn một đường **fallback prompt-based** (vòng ReAct tự viết, hợp đồng JSON
> action nằm trong prompt `tool-agent.v1.md`, `AgentActionParser` parse phản hồi) cho model không hỗ trợ
> tham số `tools`. Đường này đã được **gỡ bỏ** vì mọi model mục tiêu đều hỗ trợ native tool-calling —
> cùng với `NativeToolCallingPolicy`, `AgentActionParser`/`AgentActionDto`, `ToolSchemaBuilder` và cấu
> hình `Llm:NativeToolCalling`. Giờ chỉ còn một đường thực thi duy nhất, không phải chọn theo model.

---

## Tool = một method C# public có `[Description]`

Một "tool" chỉ là **một method C# `public`** trong một class `*Tools`, được gắn `[Description]`.
Không có interface chiến lược (`IAgentTool`) hay lớp adapter bọc method.

- `Tools/Abstractions` — **hợp đồng**: `IToolExecutionLogger` (ghi log mỗi lần gọi tool).
- `Tools/Execution` — **hiện thực**: `ToolPolicyService` (kiểm tra tool có được phép gọi) và
  `ToolExecutionLogger`. (JSON schema của tham số do `AIFunctionFactory` sinh từ chữ ký method.)
- `Tools/Registry` — `ToolDiscoveryService` quét các method có `[Description]` trong các class thuộc
  `ToolDiscoveryService.ToolTypes` rồi đồng bộ vào bảng `ToolDefinitions`; `ToolRegistry`/`IToolRegistry`
  lấy danh sách tool theo agent; `ToolRuntimeDescriptor` gói (definition + instance + `MethodInfo`) cho
  một tool runtime. Việc deserialize JSON args của model vào tham số method và invoke do
  `AIFunctionFactory` lo (xem phần vòng lặp agent ở trên).
- Các nhóm tool nghiệp vụ: `WorkspaceTools` (file chung của workspace + ngữ cảnh lượt chạy), `PocTools` (dựng
  và audit POC — dùng chung instance `WorkspaceTools` scoped của lượt chạy), `CommandTools`, `GitTools`.
  Một tool chuyển lớp (như bộ tool POC tách khỏi `WorkspaceTools`) giữ nguyên dòng `ToolDefinitions` của nó:
  `ToolDiscoveryService.RehomeMovedTools` đổi `ServiceType` tại chỗ, nên tool đã gán cho agent và cờ
  `IsActive` không đổi, và tool đó không bị coi là "mới" để tự cấp lại cho các vai.
- `Tools/PullRequests` — hạ tầng tạo PR mà `GitTools.OpenPullRequest` dùng (**không** phải tool
  gọi-được của agent): `GitHubPullRequestPublisher`/`IPullRequestPublisher` (gọi GitHub REST API),
  `PullRequestUrlBuilder` (dựng link compare khi không tạo được PR thật), `GitRemoteUrl` (parse remote
  URL dùng chung).

### Danh mục tool hiện có

| Nhóm | Tool | Chức năng |
|---|---|---|
| `WorkspaceTools` | `ListFiles` | Liệt kê file trong workspace |
| | `ReadFile(relativePath, offset, limit)` | Đọc file (<200KB trả full; lớn hơn phân trang theo `offset`; `limit` > 0 ⇒ chỉ đọc đúng ngần ấy dòng từ `offset`, không gắn nhãn "truncated" — dùng với khoảng dòng của `GetPocOutline`). File POC thì luôn đánh số dòng và gập CSS/script của shell — xem [ghi chú bên dưới](#file-poc-gập-cssscript-của-shell-khi-đọctìm) |
| | `WriteFile(relativePath, content)` | Ghi một file |
| | `WriteFiles(files[])` | Ghi **nhiều file một lần** — quan trọng cho bước Implementation để không đốt hết budget từng file lẻ |
| | `SearchFiles(keyword)` | Tìm file theo **đường dẫn** chứa keyword |
| | `SearchInFiles(keyword, pathFilter, maxResults)` | Tìm theo **NỘI DUNG** file, trả `path:dòng: text`. Đây là tool điều hướng của các bước đụng code có sẵn — xem [ghi chú bên dưới](#searchinfiles-tìm-theo-nội-dung-không-phải-theo-tên-file) |
| | `ReplaceInFile(relativePath, oldText, newText, replaceAll)` | Thay text trong file có sẵn. `oldText` phải khớp **đúng một chỗ**, nếu không thì call bị TỪ CHỐI và không ghi gì — xem [ghi chú bên dưới](#replaceinfile-khớp-nhiều-chỗ-là-từ-chối-không-phải-thay-hết) |
| `PocTools` | `SetPocContent` / `AppendPocContent` | Ghi/nối vùng HTML tính năng (`POC_CONTENT`) của `04_Implementation/poc-demo.html` — nối vài call (mỗi call gom vài màn hình) để không bị cắt token. |
| | `SetPocScript` / `AppendPocScript` | Ghi/nối vùng JS nghiệp vụ (`POC_SCRIPT`) — hiện thực business rules thật (tính toán, chuyển trạng thái, mô phỏng vai). `audit: true` chạy luôn `AuditPocContent` sau khi ghi và nối báo cáo vào kết quả |
| | `FixPocAndAudit(edits[], appendContent, appendScript)` | MỘT call cho cả vòng sửa POC: nhiều cặp `{find, replace}` (mỗi `find` khớp đúng một chỗ trong vùng nội dung/script, không đụng shell) + nối section/JS thiếu, rồi **tự chạy `AuditPocContent`** và trả báo cáo. Thay chuỗi `ReplaceInFile` lẻ để agent loop đỡ một lượt (gửi lại cả lịch sử) cho mỗi chỗ sửa — xem [workspace-and-poc.md](workspace-and-poc.md#dựng-poc-bằng-agent-nhiều-bước-gom-việc-vào-ít-lượt) |
| | `GetPocOutline()` | Bản đồ `poc-demo.html` theo SỐ DÒNG THẬT: từng màn (`section.page-view[data-view]`), từng modal, từng khai báo cấp cao của `POC_SCRIPT` (hàm, mảng/đối tượng dữ liệu) — `PocOutline.Build`, hàm thuần. Cho vòng sửa: đọc đúng khối của màn/hàm cần sửa bằng `ReadFile(offset, limit)` thay vì lật cả file (ca CMMS: 10 lượt đọc liền nhau đẩy context 94k → 168k token rồi lượt vá bị gateway cắt) |
| | `SetPocScreens(spec, audit)` / `PatchPocScreens(screens, data, appName, audit)` / `GetPocScreens()` | Chỉ ở [định dạng spec](workspace-and-poc.md#định-dạng-spec-đặc-tả-màn-hình-ir): ghi cả / thay một phần (theo tên màn, tên đối tượng) **đặc tả màn hình** `04_Implementation/poc-screens.json`, kiểm nó với bản thiết kế (`PocSpecValidator` — lỗi thì không ghi gì) rồi dựng lại vùng nội dung + menu + VIEW AS bằng `PocSpecRenderer`; kết quả liệt kê cảnh báo, khối `custom` và các hook (id khối) cho script. Ở định dạng này `SetPocContent`/`AppendPocContent` và phần sửa nội dung của `FixPocAndAudit` từ chối, chỉ sang `PatchPocScreens`. Lượt dựng mới ở định dạng spec chỉ mở `PocTools.PocSpecBuildToolNames` |
| | `AuditPocContent` | Tự soát POC: menu thiếu section, id trùng, modal trỏ id không tồn tại, CRUD lệch field, script rỗng, **độ phủ so với AI Design Spec** — agent phải sửa hết ISSUE rồi audit lại (tối đa 3 vòng) |
| `CommandTools` | `RunCommand(command, workingDirectory)` | Chạy lệnh shell **trong whitelist `Commands:Allowed`**, timeout `Commands:TimeoutSeconds` (120s). `workingDirectory` là đường dẫn **tương đối** so với workspace (rỗng = gốc workspace) — đường DUY NHẤT để `dotnet build`/`npm` chạy đúng thư mục dự án, vì toán tử shell và `cd` đều bị chặn |
| `GitTools`\* | `GitStatus(repoPath)`, `GitDiff(repoPath)` | trạng thái / diff --stat của MỘT repo |
| | `CreateBranch(repoPath, branchName, baseBranch)` | Tạo + checkout nhánh |
| | `GitCommit(repoPath, message)`, `PushBranch(repoPath, branchName)` | Commit / push |
| | `OpenPullRequest(repoPath, branchName, title, body)` | Push + tạo PR thật (có token) hoặc trả link compare — gọi **một lần cho mỗi repo** |

\* **`repoPath` là tham số BẮT BUỘC** (không có giá trị mặc định, nên thiếu nó thì `ToolArgumentValidator`
từ chối lời gọi): đường dẫn tương đối tới gốc một repo trong workspace, lấy từ khối "CÁC REPO PHẢI BÀN
GIAO" mà prompt bước Pull Request mang theo. Trước đây mọi lệnh git chạy ở **gốc workspace** — nơi không
bao giờ có repo — nên bước bàn giao chỉ nhận về `fatal: not a git repository`; tệ hơn, nếu
`AgentWorkspace:RootPath` vô tình nằm trong một repo khác thì agent commit vào NHẦM repo. Một mặc định
"gốc workspace" chỉ làm lỗi đó quay lại lặng lẽ. Danh sách repo và cách chúng được dựng:
[workspace-and-poc.md](workspace-and-poc.md#repo-đích-của-dự-án).

### Tool mặc định theo vai

Gán trong `DbInitializer.AssignDefaultToolsAsync`:

| Vai | Tools |
|---|---|
| BA | ListFiles, ReadFile, WriteFile, SearchFiles, SearchInFiles |
| Tech Lead | ListFiles, ReadFile, WriteFile, SearchFiles, SearchInFiles, GitDiff, GitStatus |
| Developer | Tất cả Workspace + POC tools (gồm SearchFiles/SearchInFiles), RunCommand, GitStatus, GitCommit, CreateBranch, PushBranch, OpenPullRequest |
| Tester | ListFiles, ReadFile, WriteFile, SearchFiles, SearchInFiles, RunCommand |
| UI/UX | WriteFile, ReadFile, ListFiles |

Bảng này khai ở **`DbInitializer.DefaultToolsByRole`** — nguồn DUY NHẤT cho cả hai đường cấp tool:

- **Lần seed đầu** (`AssignDefaultToolsAsync`) — DB rỗng.
- **Cấp bù khi có tool MỚI** (`GrantNewToolsAsync`) — `SyncToolDefinitionsAsync` trả về tên các tool
  *lần đầu xuất hiện* trong bảng định nghĩa, và chỉ chúng mới được cấp. Trước đây phần gán chỉ chạy ở
  lần seed agent đầu tiên, nên thêm một tool vào code chỉ có tác dụng trên **máy cài mới**: mọi môi
  trường đang chạy nhận được định nghĩa tool nhưng không vai nào được cấp, và triệu chứng là agent im
  lặng không bao giờ gọi nó. "Lần đầu xuất hiện" là mốc duy nhất an toàn để tự cấp — admin bỏ tick ở
  màn Agents thì lần khởi động sau tool không còn mới nữa nên không bao giờ bị cấp lại.

### `SearchInFiles`: tìm theo NỘI DUNG, không phải theo tên file

`SearchFiles` chỉ khớp **đường dẫn**, nên câu hỏi thường gặp nhất ở mọi bước đụng code có sẵn — *"chỗ
nào đang dùng cái này"* — trước đây không có tool nào trả lời được: agent phải `ListFiles` rồi `ReadFile`
mò từng file, đốt ngân sách bước trước khi viết được dòng code đầu tiên. Điều đó đau nhất ở đúng hai
chỗ đắt nhất: dự án khung Bosch (code THÊM vào một skeleton thật đã clone sẵn) và các vòng sửa lỗi
(BugFix/BuildFix sửa chính code vòng trước).

Bốn trần của một lượt tìm, mỗi trần một lý do: bỏ file > 4MB (một bundle `.min.js` gần như không bao giờ
là chỗ cần sửa; trần từng là 1MB, nhưng bản demo POC tự chứa đã nặng ~1,2MB nên SearchInFiles bỏ qua chính file
agent đang sửa và trả "No match" cả cho script nghiệp vụ của nó), quét tối đa 5000 file, tối đa 10 dòng khớp **mỗi file** (một từ khoá phổ biến khớp 400
dòng trong một file sẽ đẩy mọi file khác ra khỏi kết quả — mà chính bề RỘNG mới là thứ agent cần), và
cắt mỗi dòng ở 240 ký tự. File nhị phân nhận ra bằng byte NUL trong khối đầu (heuristic của grep) thay vì
nuôi một danh sách đuôi file — danh sách đó luôn thiếu đúng đuôi của dự án kế tiếp. `pathFilter` đi qua
đúng `GetSafeFullPath` như mọi tool file, escape thì trả lỗi dạng chuỗi chứ không ném. `pathFilter` là một
thư mục **hoặc một file** — "tìm X trong `04_Implementation/poc-demo.html`" là cách model hỏi tự nhiên nhất;
từ chối nó thì vòng nào cũng mất một lời gọi model để thử lại với thư mục cha. Tìm trong một file thì trần
"10 dòng mỗi file" không áp (không có bề rộng nào để giữ), chỉ còn `maxResults`.

### File POC: gập CSS/script của shell khi đọc/tìm

`poc-demo.html` mang theo nguyên shell (~0,8 MB, gần hết là Bootstrap nhúng tại chỗ cùng `<style>` và `<script>`
của shell) mà agent không được sửa — `FixPocAndAudit` chỉ chạm hai vùng `POC_CONTENT`/`POC_SCRIPT`. Ở lượt
dựng mới điều đó vô hại vì agent không có tool đọc; nhưng ở vòng tự sửa UAT và vòng revision thì có, và khi
đó shell là nhiễu: tìm `modal` hay `pocNavigate` trả về hàng chục dòng shell chiếm hết `maxResults`, còn đọc
từ đầu file thì phải lội ~2.300 dòng CSS mới tới nội dung (bản demo nhỏ dưới 200 KB còn bị đổ nguyên file,
~50k token, vào context).

Vì vậy với mọi file `.html` có marker `POC_CONTENT` (bản demo, ảnh chụp `poc-history/`, workspace biến thể):
`PocTemplate.ShellLineRanges` tìm các khối của shell — mọi `<style>` **mở dòng** liên tiếp ở đầu trước vùng nội
dung (thư viện nhúng `<style data-poc-vendor="…">` rồi `<style>` của shell) và mọi `<script>` mở dòng sau vùng nội
dung mà chưa tới `POC_SCRIPT` (bundle Bootstrap nhúng, script shell; POC cũ còn `<script src>` CDN) — luật "mở
dòng" để câu chữ nhắc tới thẻ trong comment không bị nhận nhầm. `ReadFile` luôn trả bản đánh số dòng THẬT, mỗi
khối gập thành một dòng `a-b: [shell <style> — n lines folded, read-only]` (khối vendor: `embedded <file>`);
`SearchInFiles` bỏ dòng khớp trong các khối và chỉ báo số lượng. Sidebar/menu, topbar và popup vẫn hiện — revision có thể đổi menu bằng
`ReplaceInFile`. Không tìm thấy khối nào (file không phải POC) thì hành vi như file thường.

### `ReplaceInFile`: khớp nhiều chỗ là TỪ CHỐI, không phải thay hết

Bản cũ dùng thẳng `string.Replace`, nên một lời gọi nhắm vào MỘT chỗ lại sửa luôn mọi chỗ giống hệt —
và tool vẫn trả `File updated`. Trên code thật (một hàm trong file vài trăm dòng) đó là hỏng dữ liệu
trong im lặng: build vẫn có thể xanh, chỗ sai chỉ lộ ra ở một tính năng không ai chạy. Nay `oldText`
phải khớp **đúng một chỗ**; khớp nhiều thì **không ghi gì cả** và observation nói rõ số chỗ khớp để
model tự thêm ngữ cảnh rồi gọi lại — cùng luật với `ToolArgumentValidator`: thà một observation bắt gọi
lại còn hơn một lần ghi sai. `replaceAll=true` là đường thoát TƯỜNG MINH cho ca thật sự muốn đổi mọi
lần xuất hiện. `oldText` rỗng bị chặn riêng: chuỗi rỗng khớp ở mọi vị trí nên `string.Replace` sẽ chèn
text mới vào giữa từng ký tự của file.

**Thêm tool mới** = viết một method public có `[Description]` trong một class `*Tools` (class mới thì
thêm vào `ToolDiscoveryService.ToolTypes`), rồi gán cho vai trong `AssignDefaultToolsAsync` (hoặc tick
trong UI Agents). Registry + `AIFunctionFactory` tự sinh schema — **không phải sửa vòng lặp agent**.

---

## Rào chắn an toàn của tool

- `Commands:Allowed` (appsettings): `RunCommand` chỉ chạy lệnh bắt đầu bằng các entry này (`dotnet`, `git status`, `npm`...).
- `AgentWorkspace:AllowedFileExtensions`: tool file chỉ đụng các đuôi cho phép.
- `WorkspacePathResolver.GetSafeFullPath`: chống path-traversal *và* chống symlink escape (resolve tổ tiên sâu nhất tồn tại rồi kiểm tra lại nằm trong workspace).
- `ToolPolicyService`: kiểm tra tool có nằm trong tập được cấp cho agent đó.
- `ToolExecutionLogger`: ghi log mỗi lần gọi tool.
