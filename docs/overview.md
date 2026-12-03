# ICOGenerator — Tổng quan

> Đọc file này trước. Nó trả lời: app giải quyết bài toán gì, ai dùng, và các mảnh ghép lớn nằm ở đâu.

**ICOGenerator là một hệ thống multi-agent dùng LLM để biến *một cuộc trò chuyện về yêu cầu phần mềm* thành *tài liệu đặc tả + demo chạy được + source code + Pull Request*, với con người duyệt ở từng cổng.**

**Tên hiển thị với người dùng là _Ideapp_** (tiêu đề trang, sidebar, mục Imprint, trang demo cho khách, dashboard Hangfire). `ICOGenerator` vẫn là tên kỹ thuật: namespace, project, repo, tên service trong telemetry, tiền tố `[ICOGen]` của email và tên committer/tác giả trong file sinh ra.

Luồng end-to-end nhìn từ người dùng:

```
User tạo Project
  └► Chat với agent BA (hỏi đáp làm rõ yêu cầu, có thể upload tài liệu nguồn:
       ảnh, PDF — kể cả bản scan, Word .docx, Excel/CSV, trang HTML mockup)
       └► "Write Requirement" → BA/UiUx dựng bản thiết kế màn hình + bảng phân quyền, rồi BA sinh Product Brief
                                (ngôn ngữ đời thường, dạng draft, sửa được nhiều lần)
            └► User bấm "Approve"
                 ├► Product Brief được chốt thành V{n}
                 ├► BA sinh AI Design Spec (bản kỹ thuật) ở một run nền riêng
                 └► Delivery Pipeline khởi động, chạy nền với CỔNG DUYỆT giữa mỗi bước:
                      POC HTML → Tài liệu kỹ thuật (BRD/SRS/FSD/UserStories) → Kiến trúc
                      → Code đầy đủ → Code Review → Testing (tự sửa lỗi khi FAIL) → Pull Request
```

Hai nhóm người dùng chính:

| Vai | Làm gì | Dừng ở đâu |
|---|---|---|
| **User** (người có nhu cầu phần mềm) | Tạo project, chat với BA, duyệt Product Brief, xem POC demo | Flow của họ dừng ở bước POC — banner báo "đội Dev sẽ tiếp nhận" |
| **TeamDev / Admin** | Đẩy các bước sau POC trên **Agent Dashboard**: duyệt/yêu cầu chỉnh sửa/từ chối từng cổng (cổng POC chỉ duyệt — góp ý bản demo bằng ghim ghi chú ở POC Review), cấu hình delivery, xem log AI | Đến khi PR được tạo |

Bên trong, "nhân sự" là 5 **AI agent** (seed sẵn): **BA** (Business Analyst), **Tech Lead**, **Developer**, **Tester**, **UI/UX** — mỗi agent có system prompt riêng, model riêng, và một tập **tool** được phép dùng (đọc/ghi file, chạy lệnh, git...). Hệ thống có đầy đủ hạ tầng vận hành: phân quyền theo role, audit log, budget chặn chi phí LLM, thông báo (in-app/Teams/email), đo chất lượng prompt (Evals), quản lý phiên bản prompt (Prompt Studio), báo cáo Usage/Delivery Quality.

Ứng dụng được xây trong bối cảnh nội bộ Bosch: có dữ liệu tổ chức (OrgUnits/Associates đồng bộ hằng ngày từ employee-api) để BA "hiểu" phòng ban thật, và tùy chọn dựng code trên khung chuẩn Bosch (.NET backend + Angular frontend).

## Các persona / role nghiệp vụ

| Role | Ý nghĩa trong app |
|---|---|
| `Admin` | Vai trò cao nhất: mặc định seed toàn bộ quyền (cấu hình được, nhưng luôn giữ quyền quản lý ma trận quyền nên không tự khóa); quản lý cấu hình, role, model, prompt, audit; vào dashboard `/hangfire` |
| `TeamDev` | Người vận hành delivery pipeline, duyệt gate, quản lý agent/model/prompt/eval — quyền do Admin cấp (không seed sẵn) |
| `User` | Tạo/xem project, trao đổi requirement, gửi feedback — quyền do Admin cấp (không seed sẵn) |

## Các AI Agent mặc định

Khi DB rỗng, hệ thống seed các agent sau:

| Agent | RoleKey | Trách nhiệm chính |
|---|---|---|
| BA | `BusinessAnalyst` | Chat khai thác yêu cầu, sinh Product Brief, AI Design Spec, technical docs |
| Tech Lead | `TechLead` | Đề xuất kiến trúc, review code |
| Developer | `Developer` | Sinh POC, implementation, bug fix, branch/commit/PR |
| Tester | `Tester` | Viết/chạy test, trả verdict PASS/FAIL |
| UI/UX | `UiUx` | Tổ chức màn hình của [bản thiết kế UX](requirement-flow.md#bản-thiết-kế-ux-ba-dựng-danh-mục-tác-vụ-uiux-tổ-chức-màn-hình) ở bước "Write Requirement" (pattern library, vị trí hành động, menu theo vai — chưa cấu hình model thì dùng model của BA); chấm hình ảnh POC (`poc-visual-review`) |

## Runtime lifecycle tổng quan

```mermaid
sequenceDiagram
    autonumber
    participant U as User/TeamDev
    participant MVC as MVC Controller
    participant UC as Application UseCase
    participant DB as AppDbContext
    participant W as Background Worker
    participant LLM as LLM Provider
    participant FS as Workspace/File Storage

    U->>MVC: thao tác trên UI
    MVC->>UC: gọi use case/query
    UC->>DB: đọc/ghi entity
    UC-->>MVC: ViewModel/Result
    MVC-->>U: HTML/JSON/SSE

    UC->>DB: enqueue WorkflowRun + AgentTask
    W->>DB: poll AgentTask Queued mỗi ~2s
    W->>LLM: gọi agent/model
    W->>FS: tool ghi artefact/source/mockup
    W->>DB: cập nhật task/run/log/document
    W-->>U: progress qua in-memory reporter/SSE
```

## Chặng của dự án (`ProjectStatus`)

Năm chặng của hành trình nhìn từ phía **người yêu cầu**, hiển thị thành badge ở cột `Status` của danh
sách Projects và ở đầu trang POC Review:

| Chặng | Đạt khi | Suy từ |
|---|---|---|
| **New** | chưa từng chat với BA | không có `AgentConversation` nào |
| **Get requirement** | đang phỏng vấn | đã có lượt chat, chưa có Product Brief |
| **Product Brief Draft** | đã bấm "Write Requirement" | có `ProductBrief.docx` chưa duyệt |
| **Product Brief Approve** | user đã duyệt Brief | có `ProductBrief.docx` bản `V{n}` (đã duyệt) |
| **POC Approve** | user đã bấm "Approve POC" | `Project.PocAcceptedAtUtc != null` |

**Không có cột `Projects.Status`** — giá trị được SUY RA tại chỗ (`Application/Projects/ProjectStatusResolver`,
một biểu thức EF chạy thẳng xuống SQL thành `CASE` + `EXISTS`). Lý do: mỗi chặng đã có nguồn chân lý riêng
và có nhiều đường ghi vào nó (duyệt Brief, soạn lại Brief từ ghi chú POC, từ chối cổng, nhân bản dự án,
nghiệm thu/rút nghiệm thu); một cột lưu sẵn buộc mọi đường phải nhớ cập nhật, quên một đường là badge nói
dối mà không test nào bắt được.

Hai luật của phép suy:

- **Chặng CAO NHẤT đã đạt**, không phải "đang làm". Dự án đã duyệt Brief rồi soạn lại bản nháp mới vẫn là
  *Product Brief Approve*, kèm cờ `HasPendingBriefDraft` (badge thêm "· đang sửa") — nếu tụt về *Draft*
  thì mỗi vòng góp ý sẽ làm badge nhảy tới nhảy lui.
- **"Chưa chat gì hết" = chưa TỪNG chat.** `AgentConversation` có query filter `ArchivedAt == null` còn
  "＋ New Chat" chỉ đóng dấu `ArchivedAt`, nên phép đếm chạy dưới `IgnoreQueryFilters()`; không thì dự án
  đã phỏng vấn cả buổi rồi bấm New Chat sẽ rơi ngược về *New*.

`ProjectStatus` **khác** `WorkflowStageKey`: enum này kể chặng của người yêu cầu, `WorkflowStageKey` kể
bước kỹ thuật của delivery pipeline — cả pipeline nằm gọn giữa *Product Brief Approve* và *POC Approve*
(xem [delivery-pipeline.md](delivery-pipeline.md)). Chặng *POC Approve* cũng là chặng KHOÁ nội dung, chi
tiết ở [workspace-and-poc.md](workspace-and-poc.md).

## Định nghĩa “done” trong hệ thống

Một project được coi là đi hết delivery khi:

1. Requirement/Product Brief được BA sinh và user approve.
2. AI Design Spec được sinh.
3. Delivery workflow lần lượt hoàn thành các stage.
4. Mỗi stage tuyến tính phải qua gate duyệt của người dùng.
5. Testing PASS hoặc hết vòng tự sửa lỗi có báo cáo.
6. Pull Request stage hoàn tất, trả link PR/compare.
