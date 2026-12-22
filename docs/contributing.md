# Công thức làm việc & quy ước code

## Thêm một tính năng mới

Ví dụ: thêm màn hình "xuất báo cáo tổng hợp project".

1. **Domain/Contracts** — cần kiểu dữ liệu mới thì entity vào `Domain/` (nhớ tạo migration). DTO thì
   hỏi *ai đọc nó*: `Services` cũng đọc → `Contracts/<Module>/`; chỉ Application/Controllers/Views
   đọc → để **cạnh use case** trong `Application/<Module>/` (xem [quy ước đặt DTO](#chỗ-đặt-dto-quyết-định-bởi-ai-đọc-nó)).
2. **Application** — tạo `Application/Projects/ExportProjectReportUseCase.cs`: một class, một file,
   một `ExecuteAsync`. Tên `Get...Query` (đọc) / `...UseCase` (ghi).
3. **Services** (nếu có logic kỹ thuật tái dùng) — gọi LLM, sinh file... đặt ở `Services/...`.
4. **Controller** — action **mỏng** gọi use case; gắn `[RequirePermission]` phù hợp. Action nhận
   `projectId` thì gắn `[RequireProjectAccess]` — quên là **fail test**, không phải fail âm thầm.
5. **View/JS/CSS** — `.cshtml` + file js/css theo màn hình trong `wwwroot/`.
6. **DI** — đăng ký vào đúng nhóm `AddXxx()` ở `Extensions/ApplicationServiceCollectionExtensions.cs`.
   Quên là `Unable to resolve service` lúc chạy.
7. **Test** — thêm ở `tests/` đúng thư mục khu vực.

Nếu một class không rơi gọn vào bước nào ở trên thì nhiều khả năng nó đang gánh quá nhiều việc — tách ra.

### Các công thức chuyên biệt

| Muốn thêm | Làm gì | Chi tiết |
|---|---|---|
| **Tool cho agent** | Một method `public` có `[Description]` trong class `*Tools` + gán cho vai | [agents-and-tools.md](agents-and-tools.md#tool--một-method-c-public-có-description) |
| **Bước pipeline** | Thêm một dòng vào `DeliveryPipeline.Steps` + giá trị stage enum + prompt template. Worker/orchestrator **không đổi** | [delivery-pipeline.md](delivery-pipeline.md) |
| **Quyền / màn hình** | `AppPermission` → `PermissionCatalog.Screens` → `[RequirePermission]` → menu `_Layout` | [screens-and-permissions.md](screens-and-permissions.md#phân-quyền-chiều-dọc--role--quyền-mức-hành-động) |
| **Kênh thông báo** | Hiện thực `INotificationChannel` + đăng ký DI | [supporting-features.md](supporting-features.md#notifications) |
| **Mục kiểm tra môi trường** (nút Test Environment) | Hiện thực `IEnvironmentCheck` ở `Services/Diagnostics/Checks/` + một dòng DI trong `AddSettingsUseCases` + khoá `EnvCheck.*` ở cả hai `.resx` | [operations.md](operations.md#kiểm-tra-môi-trường-triển-khai-nút-test-environment) |
| **Model LLM** | Màn hình **AI Models** → Create. Không cần đụng code | [llm-and-prompts.md](llm-and-prompts.md#thêm-một-model-mới) |
| **Model riêng cho một lời gọi phụ** (vd. trọng tài chạy model rẻ) | Xin suất có sẵn ở điểm gọi: `ModelSlotResolver.FindAsync(slot) ?? modelCủaAgent`, kèm lý do. Cần suất mới thì thêm giá trị `ModelSlot` + mô tả `SlotHint`. **Không** thêm cột model vào `Agents`, không tạo agent giả | [llm-and-prompts.md](llm-and-prompts.md#suất-model-dùng-chung-model-theo-vai-trò) |

---

## Quy ước phải giữ

- **Một file = một kiểu công khai** (class/record/enum/interface). Trừ DTO nhóm nhỏ liên quan chặt.
- **`namespace` = đường dẫn thư mục** (`Services/Tools/Execution/Foo.cs` → `ICOGenerator.Services.Tools.Execution`).
- **Đặt tên theo vai trò:** `...Query` (đọc), `...UseCase` (ghi), `...Vm` (view model), `I...`
  (interface), `...Service` (service nghiệp vụ).
- **Controller luôn mỏng**, không chứa logic nghiệp vụ.
- **Đừng để `Services` `using` ngược** lên `Application`/`Controllers`.
- **`Tools/Abstractions` chỉ chứa interface/record**; hiện thực ở `Tools/Execution`.
- **Đăng ký DI chỉ ở file Extensions**, đúng nhóm theo layer. Lifetime: policy/store config-bound
  stateless = Singleton; thứ gì đụng `DbContext` = Scoped; `IApiKeyProtector` **bắt buộc** Singleton.
- **Enum đã lưu DB dạng chuỗi ⇒ không đổi tên giá trị enum** đã có dữ liệu.
- **Action theo project luôn gắn `[RequireProjectAccess]`** — quyền theo role KHÔNG chặn được truy cập
  chéo giữa các project. Test sẽ fail nếu quên.
- **URL nội bộ luôn tương đối với gốc APP, không phải gốc site** — trên server app chạy dưới virtual
  directory IIS (`https://host/hcp-idea-app/`). JS gọi qua `appUrl("/Controller/Action")` (`site.js`, đọc
  base path từ `<html data-app-base>` mà `_Layout`/`_GuestLayout` đổ ra); View dùng `~/...` hoặc
  `Url.Action`; C# redirect thì ghép `Request.PathBase` hoặc `Url.Content("~/...")`. Cần link tuyệt đối
  (vd. link share để copy) thì `location.origin + appUrl("/...")`, không ghép thẳng `location.origin + "/..."`.
  Viết cứng `"/Controller/..."` chạy được ở local nhưng 404 trên server — `PathBaseUrlTests` fail build nếu lọt.
- **Prompt đổi được runtime** — nhưng bản "chín" nên export đồng bộ ngược về repo.
- **Cụm chữ mà prompt BẮT model viết và code ĐỌC LẠI phải là một hằng số + một test đồng bộ.** Đây là
  mối nối compiler không kiểm được, và nó đứt trong im lặng: code chỉ đơn giản không tìm thấy gì, không
  lỗi nào nổ ra. Khuôn có sẵn để chép: `AskedQuestionHistory.ReopenNote` + `CoverageReopenNoteRuleTests`. Khoá và
  nhãn nhóm bản đồ bao phủ cũng vậy — khung của prompt là nguồn, `CoverageGroupsTests` chốt
  `CoverageGroupKey` và nhãn ở resource theo nó. Test đọc prompt qua
  `PromptFixture.Read(promptKey)`, đừng chép lại hàm dò thư mục `Prompts/`.
- **Giao diện viết bằng TIẾNG ANH, trừ màn Requirements.** Mọi nút, nhãn, placeholder, tiêu đề, tooltip,
  tên cột, lựa chọn dropdown, thông báo ở View/JS mới đều tiếng Anh; khoá `Loc` mới cho màn thường phải có
  bản ở cả `Text.resx` lẫn `Text.en.resx`. `UiLanguageTests` fail build nếu quên. Chi tiết ở
  [architecture.md](architecture.md#ngôn-ngữ-giao-diện-tiếng-anh-trừ-màn-requirements).
- **Câu chữ viết cho NGƯỜI đi qua `Loc.T("khoá")`, không viết thẳng trong code; và đừng nhận ra một thứ
  bằng chữ người dùng đọc.** Chi tiết và lý do ở
  [architecture.md](architecture.md#câu-chữ-viết-cho-người-dùng-nằm-ở-resource-không-nằm-trong-code). Chữ gửi
  cho MODEL thì ở nguyên trong `Prompts/` và trong code.
- **Cần một helper đã có ở file bên cạnh thì DÙNG LẠI, đừng chép `private static` sang.** Bản sao thứ
  hai không bao giờ được sửa cùng bản gốc, và với các helper dưới đây thì trôi lệch = sai nghiệp vụ chứ
  không chỉ xấu code:

| Helper dùng chung | Ở đâu | Đừng chép vì |
|---|---|---|
| `ModelPriceBook` | `Services/Llm/` | tra đơn giá lệch ⇒ số ở trang Usage và trần `BudgetGuard` khác nhau |
| `TextClip` (`Clip`, `Ellipsize`, `Excerpt`, `Shorten`, `CollapseWhitespace`, `FirstLine`), `SafeFile` | `Services/Common/` | cắt chuỗi/dọn file tạm ở khắp app — trước đây ~15 bản `private` `Truncate/Clip/Shorten/TryDelete` lệch nhau chỗ có/không "…", có/không trim |
| `AiDesignSpecFormat.IsLevel2Heading/Level2HeadingText/NextLevel2Heading` | `Services/Requirements/Spec/` | luật DUY NHẤT nhận tiêu đề mục `## …` của spec/Brief — từng có bốn regex khác nhau, cùng một dòng thụt lề là ranh giới mục ở parser này mà là dòng thân ở parser kia |
| `BAAgentResolver` | `Services/Requirements/` | mọi chỗ cần agent BA (kể cả `WorkflowOrchestrator`, các vòng học) — cùng thứ tự, cùng định nghĩa "đã cấu hình model" |
| `ChecklistLessonDistiller` | `Services/Learning/` | lời gọi LLM + đường lùi parse chung của ba vòng học (`ChecklistGap`/`PocFeedback`/`StageRevision`MemoryService) |
| `DocumentFigures` | `Services/Requirements/Sources/` | trần số hình, luật chọn hình lớn nhất, tên file `figure-{n}` và mốc `[Hình n]` chung cho Word/HTML/PDF |
| `site.js`: `escapeHtml`, `antiForgeryToken`, `formatLocalTime`, `whenPageVisible`, `tablistKeyTarget` | `wwwroot/js/` | nạp ở mọi trang qua layout — đừng định nghĩa lại `esc`/`escapeHtml` cục bộ; vòng poll mới `await whenPageVisible()` trước mỗi nhịp để tab nằm nền không gọi server; thanh tab mới lấy phím ←/→/Home/End từ `tablistKeyTarget` |
| `RequirementText.Normalize/OneLine` | `Services/Requirements/` | `Normalize` là phép SO KHỚP của mọi bảng chốt — hai bản khác nhau ⇒ cùng dữ liệu vào hai bảng lại khớp/không khớp khác nhau (đã từng: ba bản có chốt null, ba bản không) |
| `PocCommentDigest` | `Services/Poc/` | định dạng dòng ghi chú POC là hợp đồng với bốn prompt |
| `ProcessRunner` | `Services/Common/` | chạy tiến trình ngoài có timeout, kill cả cây và trần output — tự dựng `Process` lại là quay về lỗi `GitCli` treo khi seed repo |
| `EmailNotificationText` | `Services/Notifications/Channels/` | hai kênh mail phải gửi cùng một lá thư |
| `PocDemoResponse` | `Controllers/` | header CSP `sandbox` là rào chắn bảo mật, không phải tiện ích |
| `CoverageStatus` | `Contracts/Requirements/` | bốn tên trạng thái của bản đồ bao phủ nằm trong JSON đã lưu và là điều kiện của mọi cổng — một chỗ chép sót thì cổng đọc sai trạng thái, im lặng |
| `RequirementScreenText` | `Contracts/Requirements/` | chữ mà **cả server lẫn `requirements.js` cùng vẽ**; xem [Chữ hai bên cùng vẽ](#chữ-hai-bên-cùng-vẽ-chỉ-được-viết-ở-server) |
| `PassthroughApiKeyProtector` | `tests/ICOGenerator.Tests/` | xem [testing.md](testing.md) |

### Chữ hai bên cùng vẽ chỉ được viết ở server

Màn Requirements được vẽ HAI lần: server lúc tải trang / sau F5, `wwwroot/js/requirements.js` lúc dựng lại
các bảng ở frame `done` của một lượt chat. Nhãn nút, tooltip, **placeholder và nhãn trợ năng của ô nhập
trong các bảng** (bảng cột, popup phân quyền), cùng các giá trị từ vựng (`CoverageStatus`, `PermissionScope`)
mà cả hai bên cùng vẽ **chỉ được viết ở C#**: `RequirementScreenText.Vocabulary()`
serialize chúng vào `window.REQUIREMENTS_VOCAB` — thẻ script đặt TRƯỚC `requirements.js` vì file đó đọc khối
này ngay lúc nạp — còn JS đọc qua `REQ_TEXT` / `COVERAGE_STATUS` / `PERM_SCOPES`.

`RequirementScreenText.LlmFailurePrefix` nằm cùng chỗ đó vì cùng lý do, dù nó không phải nhãn: tiền tố
`⚠️ Lời gọi AI thất bại` được server ghi vào `AgentConversation.Message`, ba tầng server đọc lại bằng
`StartsWith` (lọc transcript, rút lịch sử câu hỏi, quyết định cho "Thử lại"), và `requirements.js` cũng
`startsWith` chính nó để dựng nút Thử lại. Đây là cụm chữ đi qua nhiều ranh giới nhất của màn này —
để nó nằm ở `Services` thì bản JS chỉ còn nối với nó bằng một dòng chú thích.

Chép chữ sang JS thì hỏng theo kiểu không ai thấy: đổi nhãn ở Razor xong, thêm một dòng bảng trong cùng
phiên chat thì dòng mới mang nhãn cũ, và không có gì đỏ lên. `RequirementScreenVocabularyTests` chặn cả hai
chiều — JS đọc khoá server không gửi, và các bản chép mọc lại.

Nhãn chỉ MỘT bên vẽ thì để nguyên tại chỗ của nó; kéo vào khối từ vựng là dựng một tầng gián tiếp không mua
được gì.
Riêng ca "server render sẵn một nhãn, JS chỉ đảo qua lại giữa nó và một nhãn khác" thì rẻ hơn nữa: đọc lại
nhãn từ chính DOM (`poc-frame.js` với nút ghim, `agent-dashboard.js` với biển "đang chạy").

### Icon: font bootstrap-icons, trừ nút chỉ-có-icon

Mặc định dùng `<i class="bi bi-*">`. Font **tự host** ở `wwwroot/lib/bootstrap-icons/` (bản 1.13.2, chép
nguyên từ gói npm `bootstrap-icons`: `bootstrap-icons.min.css` + `fonts/` + `LICENSE`), nạp bằng `<link>` ở
`_Layout`/`_GuestLayout` — không dùng CDN vì app chạy trong mạng nội bộ, CDN bị chặn là mất icon mà không
ai báo lỗi. Nâng bản: tải gói npm mới, chép đè đúng ba thứ trên (giữ cấu trúc `fonts/` vì CSS gọi font bằng
đường dẫn tương đối), rồi soát các class `bi-*` đang dùng còn tồn tại trong CSS mới. Đừng sửa tay file trong
`wwwroot/lib/`.

Menu sidebar thêm class `.nav-ico` để có hộp 20×20 cố định — glyph font rộng hẹp khác nhau, không ghim hộp thì nhãn
chữ so le và sidebar thu gọn canh giữa lệch từng dòng. Hộp phải ghi thẳng `width`/`height`, đừng để
`line-height` suy ra: font tải hỏng là `::before` rỗng và hộp tụt về 0.

Ngoại lệ — **giữ SVG nội tuyến** (`<svg class="ico">`) cho điều khiển **không có nhãn chữ đi kèm**: nút
thu gọn sidebar, nút đóng modal, bút chì sửa tại chỗ (`Views/Projects/Index.cshtml`,
`Views/AgentDashboard/Index.cshtml`), caret/kính lúp do JS dựng (`wwwroot/js/dropdown.js`,
`Views/Shared/_CommandBar.cshtml`). Font không tải được thì icon có nhãn chữ vẫn dùng được, còn nút
chỉ-có-icon biến thành ô trống không ai bấm. Cùng lý do, chevron của `PocTemplate` giữ SVG vì animation
xoay bám `.nav-chevron`.

### Thanh lệnh và thanh lọc: hai component chung, không tự dựng

- **Cấp trang** (bộ lọc + tìm kiếm bên trái, hành động bên phải): partial `Shared/_CommandBar` với
  `CommandBarModel`, CSS ở `command-bar.css`.
- **Trong card, đầu bảng hay popup** (vài ô lọc/ô nhập + nút): `.filter-bar` (+ `.boxed` nếu cần khung
  xám), mỗi ô có caption bọc `.filter-field`, nhóm nút bọc `.filter-actions` — định nghĩa ở `site.css`.
  Mọi phần tử giãn bằng phần tử cao nhất nên nút luôn thẳng hàng với field.

CSS của màn hình chỉ đặt **bề rộng** cho ô/combo; đừng đặt chiều cao, `align-items` hay `align-self` cho
nút/field ở file riêng — mỗi màn tự chỉnh là cách các nút bị lệch so với ô bên cạnh.

### Bảng rỗng: một câu chung "No items to display."

Bảng chưa có dữ liệu vẫn hiện đủ header; thân bảng là **một** dòng trải hết các cột, chữ
`No items to display.`, nền xám (`tr.table-empty-row` / `td.table-empty` ở `site.css`). Đừng thay cả bảng
bằng một `<div>` thông báo, và đừng viết câu riêng cho từng màn.

- Bảng render ở server: `<partial name="_EmptyTableRow" model="<số cột>" />` trong `<tbody>`.
- Bảng render bằng JS: `emptyTableRow(<số cột | table | tbody>)` ở `site.js` (hằng `EMPTY_TABLE_TEXT`).
  Câu chữ ở partial và hằng JS phải trùng nhau.
- Lưới an toàn: `site.js` tự chèn dòng này vào mọi bảng có `<thead>` mà `<tbody>` không còn dòng nào
  (theo dõi bằng `MutationObserver`). Bảng không phải danh sách dữ liệu — bảng nhập liệu, bảng so sánh,
  và mọi bảng của màn Requirements (màn đó giữ tiếng Việt) — gắn `data-no-empty-row` để tắt.
- Ngoại lệ duy nhất: đã có dữ liệu nhưng **bộ lọc** ra rỗng thì màn tự nói câu "… match the filter"
  (`emptyTableRow(n, "…")` hoặc tự viết dòng cùng class) — người dùng cần biết là do lọc chứ không phải
  chưa có gì. Ô tìm kiếm của command bar có dòng "No results found." riêng của nó.

### Cột Actions: một dải nút biểu tượng, cùng một component cho mọi bảng

Mọi bảng có thao tác theo dòng dùng **cùng một** khuôn ở `site.css`, không tự chế nút chữ hay class riêng:

```html
<th class="actions-col">Actions</th>
…
<td class="actions-col">
  <div class="row-actions">
    <a class="icon-btn icon-btn--accent" data-tip="Details" aria-label="View details of X" …><i class="bi bi-eye" aria-hidden="true"></i></a>
    <form method="post" …><button class="icon-btn danger" data-tip="Delete" aria-label="Delete X">…</button></form>
  </div>
</td>
```

- Tiêu đề cột luôn là **`Actions`** (không `Action`, không để trống) — trừ bảng `table-layout:fixed` đã
  ghim bề rộng cột (bảng log của Agent Dashboard).
- Mỗi thao tác là `.icon-btn` 32×32; nhãn nằm ở `data-tip` (tooltip vẽ bên trái, không bị khung cuộn
  ngang xén) + `aria-label` — **không** dùng `title` (hai tooltip chồng nhau). Thao tác chính của dòng
  thêm `.icon-btn--accent`, thao tác phá huỷ (xoá, huỷ, thu hồi) thêm `.danger`, thao tác chưa làm được
  dùng `<span class="icon-btn is-disabled">` để giữ chỗ cho dải khỏi so le.
- Thao tác POST cứ bọc `<form>` ngay trong `.row-actions` — `site.css` cho form `display: contents` nên
  nút vẫn xếp vào dải. Nhóm "đi tới màn khác" tách khỏi nhóm "thao tác trên dòng" bằng `.act-group`.
- Ngoại lệ: màn Requirements (bảng nhập liệu, tiếng Việt) và bảng so sánh dạng chuyển vị (POC Variants,
  mỗi cột là một bản) — ở đó nút nằm trong ô dữ liệu, không phải cột Actions.

### Ô nhập: dùng field tích hợp của `site.css`, đừng khai lại

Mọi ô nhập trong app là một **field tích hợp kiểu Bosch**: nền xám đặc, một gạch chân, và khi có
`<label>` đứng NGAY TRƯỚC ô thì nhãn thành caption dính vào đỉnh ô — hai nửa chung một nền (xanh nhạt
khi focus) và một gạch chân nên đọc ra MỘT control. Toàn bộ nằm ở khối Forms của `site.css` (biến
`--input-bg`/`--input-underline`/`--input-focus-bg`, các rule `label:has(+ input|textarea|select)`), áp
cho thẻ trần — nghĩa là markup đúng chuẩn **không cần class nào**:

```html
<label for="fbMessage">Nội dung *</label>
<textarea id="fbMessage" rows="3"></textarea>
```

Khai lại nền/viền/cỡ chữ/padding cho ô nhập ở css riêng của trang là cách ô đó lệch khỏi phần còn lại
của app: sai cỡ chữ, sai padding, và tệ nhất là caption tách rời khỏi ô. Popover ghi chú Brief từng
dính đúng lỗi này (`.brief-note-popover-input` chép lại nền + gạch chân với cỡ chữ 13px và padding
riêng, nhãn thì đè thêm cỡ chữ/màu) nên nhãn xám bay lơ lửng phía trên một ô xám khác.

Hai điều kiện dễ hỏng khi ô nhập nằm trong một khối `display: flex`:

- **Nhãn và ô phải nằm chung một khối, không có gì chen giữa.** `gap` của flex cha mà rơi vào giữa
  chúng là caption rời khỏi đỉnh ô. Bọc cặp ấy trong một `div` riêng (mẫu:
  `.brief-note-popover-field`).
- **Lead của caption tắt bằng biến, không bằng `:has()` đấu specificity.** Caption tự chừa
  `margin-top: 16px` để tách field này với field phía trên khi form xếp dọc; layout tự quản khoảng
  cách bằng flex/gap thì đặt `--field-caption-lead: 0` trên container — biến kế thừa nên không phải
  ganh specificity với chuỗi `:not(...)` dài của rule gốc.

### Hộp thoại: chiều cao có trần, cuộn trong thân

`.modal-backdrop` là lưới canh giữa (`site.css`), nên hộp thoại cao hơn màn hình sẽ tràn ra cả hai
đầu và **phần tràn không cuộn tới được** — trên laptop màn thấp, một form dài (Add/Edit Model) mất
luôn hàng nút cuối. Vì vậy `.modal` mặc định đã có `max-height: 100%` + `overflow-y: auto`: hộp thoại
luôn nằm trọn trong màn hình và tự cuộn phần dư. Đừng gỡ cặp thuộc tính đó khi thêm modal mới.

Hộp thoại nào cần **tiêu đề/hàng tab đứng yên** khi cuộn thì tự khai `max-height` cho `.modal` và đặt
`overflow-y: auto` ở đúng khối thân (mẫu: `.eval-wide-modal` + `.eval-detail-body`, `.poc-tech-panel`).

Hệ quả cần biết khi đặt `<select>` trong modal: panel của combo (`dropdown.js`) nếu nằm trong dòng chảy
của hộp thoại sẽ bị `overflow` cắt, đồng thời đội chiều cao hộp lên làm mọc thanh cuộn — với danh sách
dài (Org Unit ~200 đơn vị) là vỡ hẳn bố cục. `dropdown.js` xử lý sẵn — lúc mở, nó chuyển panel sang
`position: fixed` (class `.ms-combo-panel--floating`) và tự tính toạ độ theo nút bấm, nên panel **nổi đè
lên** hộp thoại thay vì nằm trong: không bị cắt, không cộng vào chiều cao cuộn, tự lật lên trên khi hụt
chỗ bên dưới, và bám theo nút khi cuộn/đổi kích thước cửa sổ. Panel vẫn là con của combo trong DOM nên
đóng modal là nó biến theo. Gặp tổ tiên tạo containing block cho `fixed` (`transform`/`filter`/`contain`)
thì tự lùi về cách cũ: thả xuống rồi cuộn hộp cho panel lọt khung. Đừng chép logic đó ra view.

### Chỗ đặt DTO quyết định bởi ai đọc nó

Không phải bởi "nó là DTO":

| Kiểu dữ liệu | Đặt ở | Dấu hiệu nhận biết |
|---|---|---|
| Đi qua ranh giới `Services ↔ Application` — schema LLM trả về, input dựng `.docx` | `Contracts/<Module>/` | thuần POCO, **0 `using` ngoài**, không logic |
| Chỉ `Application`/`Controllers`/`Views` đọc — `XxxVm`, `XxxPage`, `XxxResult` | `Application/<Module>/`, cạnh use case sinh ra nó | có thể dùng `Domain`, được phép có property tính toán cho view (`TotalPages`, `HasNext`) |
| POCO cấu hình bind từ `appsettings.json` | `Configuration/` | có `const string SectionName` |
| Filter/attribute của MVC (`ActionFilter`, `IDashboardAuthorizationFilter`…) | `Web/Filters/` | phụ thuộc pipeline web — `Services` không được `using` nó |

**Cấu hình mới** theo một khuôn: kiểu tên `…Settings` trong `Configuration/`, có `const string SectionName`,
và chỉ được đọc ở `Extensions/ApplicationServiceCollectionExtensions.cs` bằng
`configuration.GetSection(XxxSettings.SectionName).Get<XxxSettings>() ?? new XxxSettings()` rồi
`AddSingleton` — service nhận thẳng `XxxSettings` qua constructor, không nhận `IConfiguration`. Các chỗ cũ
còn lệch khuôn, để nguyên vì đổi cách bind có thể đổi giá trị mặc định: `LlmSettings` và
`Services/Budget/BudgetPolicy` có ctor nhận `IConfiguration` (đọc từng khoá kèm giá trị mặc định; `BudgetPolicy` còn dùng
enum `BudgetPeriod` của `Services` nên chưa vào `Configuration/` được), `DatabaseLogSettings` bind bằng
`services.Configure<T>`, `Services/Tools/ToolAllowlists` đọc khoá lẻ.

Đừng gom hết vào `Contracts/` cho "thống nhất": `Contracts/` mất tính thuần POCO, còn model bị tách
khỏi use case sinh ra nó. Ngược lại, đừng để POCO mà `Services` cần đọc nằm trong `Application/` — đó
là cách vi phạm chiều phụ thuộc lọt vào.

---

## Cạm bẫy đã biết (đọc trước khi sửa sâu)

- **Chat BA chạy đồng bộ trong request** — luồng job `AgentJob`/`AgentJobRunner` cũ đã gỡ hẳn (bảng đã
  drop); đừng dựng lại trừ khi nối vào UI. Pipeline nền dùng `WorkflowRun` + `AgentTask`.
- **Đường fallback prompt-based cho agent đã gỡ** — chỉ còn native tool-calling; đừng tìm
  `AgentActionParser`/`ToolSchemaBuilder` (không còn tồn tại).
- **Worker generic** — muốn đổi hành vi hand-off thì sửa `ApproveStageUseCase`/`DeliveryPipeline`,
  không nhét `if/else` theo stage vào worker (ngoại lệ duy nhất được phép: chu trình BugFix và nhánh
  TechnicalDocs, đã cô lập sẵn).
- **`MaxSteps` = số lời gọi LLM của một task** — bước sinh nhiều file phải khuyến khích `WriteFiles`;
  hết budget có pha salvage nhưng đừng dựa vào nó.
- **`WorkflowProgressReporter` in-memory** — nhiều instance app (scale-out) sẽ không chia sẻ tiến độ
  live; kiến trúc hiện tại giả định single instance (worker nền cũng vậy).
- **Migration là SQL-Server-specific** — sinh migration phải để `ConnectionStrings:DefaultConnection` có giá trị (⇒ SqlServer).
  Sqlite dùng `EnsureCreated`, đổi schema khi dev Sqlite = xóa file `ICOGenerator.db*`.
- **Pipeline team build bằng SDK 8.0.3xx, máy dev thường là 8.0.4xx** — code dùng được ở bản mới có thể
  đỏ bên team. Ca đã gặp: `new JsonArray(x)` (một đối số lẻ) bị Roslyn 4.10 gắn vào overload
  `params ReadOnlySpan<JsonNode?>` rồi báo `CS8652: params collections ... Preview`. Viết
  `new JsonArray { x }` hoặc truyền hẳn mảng; `JsonArrayParamsCompatTests` fail nếu lọt.
