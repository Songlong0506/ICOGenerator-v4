# Test & xác minh end-to-end

## Unit test

```bash
dotnet test          # xUnit; EF chạy Sqlite — không cần SQL Server/LLM
```

Bố cục test khớp bố cục code — sửa ở đâu, tìm test ở thư mục cùng tên. Các parser (verdict, judge, chat reply...), cổng readiness tất định, use case cổng duyệt, budget, notification, prompt studio... đều có test.

Test nào dựng `AppDbContext` cũng cần một `IApiKeyProtector`; dùng `PassthroughApiKeyProtector` ở gốc
`tests/ICOGenerator.Tests/` — nằm ở namespace cha nên các namespace con thấy được mà không cần `using`.
**Đừng khai lại nó dưới dạng `private sealed class`** trong file test: đã từng có 84 bản sao và một bản
trôi lệch chữ ký đủ để build sinh cảnh báo.

## Xác minh end-to-end không cần hạ tầng thật — skill `verify`

`.claude/skills/verify/SKILL.md` (dùng được cả như tài liệu chạy tay):

1. Build rồi **chạy DLL trực tiếp** với env Development (Sqlite) — nhớ `Encryption__ApiKeyKey` bất kỳ và `AgentWorkspace__RootPath` hợp lệ.
2. Dựng **LLM stub OpenAI-compatible** — **bắt buộc hỗ trợ SSE streaming** (`stream:true`); stub trả JSON thường thì agent "chạy xong" nhưng Output rỗng. Trỏ model vào stub bằng UPDATE bảng `AiModels` (ApiKey plaintext vẫn đọc được nhờ passthrough).
3. Seed trạng thái workflow bằng SQL nếu cần (enum lưu TEXT; **datetime format EF: `YYYY-MM-DD HH:MM:SS.ffffff`, dấu cách không phải 'T'**).
4. Cần nhiều tình huống trên **cùng một điểm xuất phát** (cùng buổi phỏng vấn BA, cùng file nguồn, cùng các bảng đã chốt) thì nhân bản dự án ở trang Projects thay vì seed tay: nút nhân bản mỗi dòng, chọn "bản sao đầy đủ" (rẽ nhánh từ đúng chặng đang đứng) hoặc "chỉ phần yêu cầu" (chạy lại delivery từ đầu). Bản sao không mang theo log gọi model, link chia sẻ POC và task đang dở — xem [workspace-and-poc.md](workspace-and-poc.md#nhân-bản-dự-án-thử-nhiều-tình-huống-trên-cùng-một-điểm-xuất-phát).
5. Lái UI bằng Playwright; selector cổng duyệt: `#delivery-gate`, `#dg-approve-form`, `#dg-revise-btn`, `#revise-modal`... Gate poll ~2.5s, worker nhặt task ~2s.

## Đóng vai người dùng với LLM thật — skill `e2e-journey`

`.claude/skills/e2e-journey/` lái trọn hành trình tạo project → chat BA → Write Requirement → ghi chú Brief →
Approve → POC → ghim ghi chú / Share / khách ghi chú / gửi Dev sửa → Approve POC, trên một instance riêng
(`LocalRole=HCP_IDEAAPP_API.ITA.ADMIN`) và model thật, rồi ra báo cáo chi phí, thời gian từng giai đoạn, lời gọi hỏng và kết quả tự
kiểm POC (đọc thẳng `AgentModelCallLogs`). Khác `verify` (stub LLM, kiểm một thay đổi): skill này đo **chất
lượng và giới hạn** của cả tuyến trên một đề bài nghiệp vụ thật.

Sau khi duyệt POC, `delivery status|approve|mode-techlead|retry|wait` lái tiếp các cổng của Agent Dashboard (Architecture,
Implementation…) qua HTTP; không nằm trong `autopilot` vì các bước này đắt.

Hai điểm thiết kế để lặp lại nhiều lần mà rẻ:

- **Người dùng giả lập** là một model nhỏ chạy qua `claude -p` (tắt tool/setting/MCP, system prompt riêng ⇒ ~450
  token vào, ~0,002 USD/lượt), trả lời theo một file **persona** — chế độ `autopilot` chạy cả hành trình trong một
  lệnh. Agent điều khiển chỉ đọc báo cáo cuối thay vì nhìn từng lượt.
- **Không chụp màn hình mặc định**: widget đang chờ (lựa chọn, câu hỏi gộp, cổng Write) được đọc từ
  DOM thành vài dòng chữ; nội dung dài (Brief, chữ từng màn POC, transcript) ghi ra file trong thư mục run. Chờ
  Spec/POC bằng `GET /AgentDashboard/WorkflowStatus` thay vì nhìn trang.
