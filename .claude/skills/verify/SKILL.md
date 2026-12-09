---
name: verify
description: Chạy ICOGenerator end-to-end trong môi trường không có SQL Server / LLM thật (Claude Code web, CI) để xác minh một thay đổi bằng cách lái UI thật.
---

# Verify ICOGenerator end-to-end (không cần SQL Server / LLM thật)

## Build & chạy app (Sqlite)

Sqlite bật khi connection string **rỗng** — env var `ConnectionStrings__DefaultConnection=` (không giá trị) đè chuỗi SQL Server trong `appsettings.json`; DB file `ICOGenerator.db` đã .gitignore. Vẫn **chạy DLL trực tiếp** với `ASPNETCORE_ENVIRONMENT=Development` — `launchSettings.json` ép `Production` khi `dotnet run`, mà env Development mới nới `Cookie.SecurePolicy` để login chạy được qua HTTP:

```bash
dotnet build -v q
ASPNETCORE_ENVIRONMENT=Development ConnectionStrings__DefaultConnection= Encryption__ApiKeyKey=verify-key \
  EmployeeApi__SyncCron= AgentWorkspace__RootPath=/tmp/ico-workspaces ASPNETCORE_URLS=http://127.0.0.1:5099 dotnet bin/Debug/net8.0/ICOGenerator.dll
```

- `Encryption__ApiKeyKey` bắt buộc (fail-fast nếu thiếu); giá trị bất kỳ.
- Boot xong DB tự migrate/EnsureCreated + seed: 5 agents, 2 AiModels. **Không** có OrgUnits/Associates: chúng đồng bộ từ employee-api (Hangfire), ở đây tắt bằng `EmployeeApi__SyncCron=` (rỗng). Test màn tạo project thì tự chèn một dòng `OrgUnits` (`OrgUnitCode`, `DisplayName`, `IsDelete=0`).
- **KHÔNG có form đăng nhập**: `IdentityServer:LocalRole = HCP_IDEAAPP_API.ITA.ADMIN` (mặc định) tự phát cookie role Admin ngay tại
  `/Account/Login` (`AccountController.SignInLocalAsync`), claim `Name` = `ADMIN` (user tự tạo ở lần đầu, tên = nhãn ngắn của `IdentityServer:LocalRole`; DB cũ đã có user `Admin` thì dùng lại user đó). Nhưng nó
  **rơi mất ReturnUrl có query string** ⇒ vào một trang bất kỳ (`/`) trước để lấy cookie, rồi mới `goto`
  URL kèm `?projectId=…`; đi thẳng vào là bị đẩy về `/` và tưởng là lỗi phân quyền.

## LLM stub (để workflow agent chạy thật)

Model seed trỏ endpoint không tồn tại (và một model có ApiKey rỗng → lỗi "Value cannot be an empty string (Parameter 'key')"). Dựng stub OpenAI-compatible rồi trỏ model vào:

- Stub PHẢI hỗ trợ **SSE streaming** (`stream:true`) — trả JSON thường thì agent chạy "thành công" nhưng Output rỗng.
- `created` trong mỗi chunk là Unix **giây** (`Math.floor(Date.now()/1000)`). Trả mili giây thì MỌI lời gọi fail với `Valid values are between -62135596800 and 253402300799, inclusive. (Parameter 'seconds')` — lỗi này bị mã hoá trong `AgentModelCallLogs.ErrorMessage` (AES-GCM, key = SHA-256 của `Encryption__ApiKeyKey`) nên UI chỉ hiện lượt hỏng chung chung.
- Prompt chat của BA cũng **nhắc tới** "Bản đồ bao phủ yêu cầu" (bản đồ được nhét vào ngữ cảnh). Stub muốn trả nội dung khác nhau theo từng lượt thì phải khớp **dòng đầu** của system prompt (`# Vai trò: …`), khớp cả body là trả nhầm bản đồ vào chỗ lời thoại.
- Ghi request body ra file để soi prompt app thực sự gửi.
- Stub phải trả **CẢ HAI dạng**: SSE khi request có `stream:true`, JSON `chat.completion` thường khi không. Đường structured output (`ChatStructuredAsync`, lượt chat BA đi qua đây) KHÔNG stream — trả SSE cho nó thì lượt hỏng với `'d' is an invalid start of a value` (client đọc `data: ` như JSON).
- Trỏ model: `UPDATE AiModels SET Endpoint='http://127.0.0.1:5098/v1', ApiKey=<đã mã hóa>`. **ApiKey plaintext KHÔNG dùng được**: `AesApiKeyProtector.Unprotect` thấy thiếu tiền tố `enc:v1:` thì coi là *chưa cấu hình* và trả chuỗi rỗng ⇒ mọi lời gọi chết ở `Value cannot be an empty string (Parameter 'key')`. Sinh giá trị hợp lệ bằng node (định dạng: `enc:v1:` + base64(nonce 12B | tag 16B | ciphertext), khóa = SHA-256 của `Encryption__ApiKeyKey`):

```bash
node -e 'const c=require("crypto");const k=c.createHash("sha256").update("verify-key").digest();
const n=c.randomBytes(12);const e=c.createCipheriv("aes-256-gcm",k,n,{authTagLength:16});
const t=Buffer.concat([e.update("sk-stub","utf8"),e.final()]);
console.log("enc:v1:"+Buffer.concat([n,e.getAuthTag(),t]).toString("base64"))'
```

## Seed trạng thái workflow (không có sqlite3 CLI — dùng python3)

Enum lưu dạng **TEXT** (`'WaitingForHuman'`, `'ArchitectureDesign'`…). Project cần đủ các cột NOT NULL (Status=1, các *Count=0). **Datetime phải format EF: `'YYYY-MM-DD HH:MM:SS.ffffff'` (dấu CÁCH, không phải 'T')** — sai format là mọi ORDER BY datetime lệch.

Hai chỗ nữa làm hàng seed "đúng" mà app không thấy:

- **Guid lưu TEXT CHỮ HOA** (`'B16C2794-BFA2-…'`). So sánh của Sqlite phân biệt hoa/thường ⇒ insert id lowercase là mọi `WHERE Id = @id` trượt, và màn hình chỉ im lặng redirect về danh sách dự án như thể project không tồn tại. Dùng `str(uuid.uuid4()).upper()`.
- **`Projects.CreatedByUsername` phải khớp người đang đăng nhập** (`'ADMIN'` trên DB mới) trừ khi role có `ProjectsViewAll`: `[RequireProjectAccess]` trả về giống hệt ca "không tồn tại", nên thiếu cột này cũng chỉ thấy một cú redirect.

```python
# WorkflowRun WaitingForHuman tại stage X + AgentTask Completed cùng loại = cổng duyệt mở
```

## Lái UI

Playwright global: `require('/opt/node22/lib/node_modules/playwright')` + `executablePath: '/opt/pw-browsers/chromium'`.
Selectors cổng duyệt (Agent Dashboard `/AgentDashboard?projectId=...`): `#delivery-gate`, `#dg-approve-form`, `#dg-reject-form`, `#dg-revise-btn`, `#dg-retry-form`, `#revise-modal`, `#dg-status`, `#dg-timeline`, `#dg-revise-note`. Gate poll ~2.5s; worker nhặt task Queued ~2s.

## Gotchas

- App fail SqlServer lúc boot = thiếu env var rỗng `ConnectionStrings__DefaultConnection=` (mặc định `appsettings.json` là chuỗi SQL Server).
- Worker chạy nền sẽ TỰ nhặt task Queued ngay — muốn quan sát trạng thái tĩnh thì đừng seed task Queued.
- DB 4KB là bình thường (WAL); file `ICOGenerator.db*` đã gitignore.
- **Sau khi chạy app trên Linux, XÓA thư mục rác `C:\Study App\ICOGeneratorWorkspaces` và `Logs/` trong repo root** — `AgentWorkspace:RootPath` là đường dẫn Windows nên Linux tạo thư mục literal chứa backslash, làm `dotnet build` fail `MSB3552 (**/*.resx cannot be found)`. Muốn tránh hẳn thì set env `AgentWorkspace__RootPath=/tmp/ico-workspaces` khi chạy.
