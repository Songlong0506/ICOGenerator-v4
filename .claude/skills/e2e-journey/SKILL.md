---
name: e2e-journey
description: Đóng vai người dùng chạy trọn hành trình ICOGenerator (tạo project → chat BA → Write Requirement → ghi chú Brief → Approve → POC → ghim ghi chú, Share, khách ghi chú, gửi Dev sửa → Approve POC) với LLM thật, rồi ra báo cáo chi phí/thời gian/lỗi. Dùng khi được nhờ "test toàn bộ quy trình", "đóng vai user", "chạy thử tới approve POC".
---

# E2E user journey (tốn ít token)

Driver: `.claude/skills/e2e-journey/journey.py` (Python + Playwright headless, đã cài sẵn trên máy dev). Mọi
selector của các màn đã nằm trong script — **không tự dò DOM, không chụp ảnh** trừ khi thật sự cần nhìn.

## Quy tắc tiết kiệm token

1. **Ưu tiên `autopilot`**: một model nhỏ (Haiku qua `claude -p`, ~0,002 USD/lượt) đóng vai người dùng theo file
   persona, cả hành trình chạy trong MỘT lệnh. Chạy bằng `run_in_background`, KHÔNG poll — chờ thông báo xong
   rồi đọc `report.md`. Mỗi lượt tool của agent đọc lại cả context, nên số lượt mới là thứ đắt nhất.
2. Đọc **file** trong thư mục run thay vì bắt script in ra: `report.md`, `progress.log`, `transcript.md`,
   `brief_v*.txt`, `poc-screens.md`, `poc-tech.txt`, `permissions.json`. Đọc bằng `grep`/`head` đúng phần cần.
3. Không screenshot. Cần nhìn bố cục thì `poc-check --shots` (JPEG q60, chỉ màn chưa thấy) rồi đọc 1–2 ảnh.
4. Lệnh hỏng thì đọc dòng lỗi cuối, đừng chạy lại cả hành trình — mọi lệnh nối tiếp từ `state.json`.

## Chạy

```bash
J=.claude/skills/e2e-journey/journey.py
export PYTHONIOENCODING=utf-8 E2E_RUN_DIR=<scratchpad>/e2e-<tên>   # mỗi lần test một thư mục
python $J up                       # instance riêng ở :5099, LocalRole=HCP_IDEAAPP_API.ITA.ADMIN, cùng DB appsettings (--sqlite: DB tạm)
python $J autopilot .claude/skills/e2e-journey/scenarios/cmms.json      # run_in_background; 1–3 giờ
python $J report                   # (autopilot tự gọi ở cuối) → <run>/report.md
python $J down
```

- Build mới chưa vào `bin/Debug` (exe đang bị instance khác khoá) ⇒ build ra thư mục riêng rồi `up --dll <dir>/ICOGenerator.dll`.
- `--stop-after interview|brief`: dừng sớm để soát giữa chừng; chạy tiếp bằng các lệnh rời dưới đây.
- Scenario: `project`, `persona` (file hồ sơ — mọi điều "người dùng" biết), `opening`, `attachments`,
  `briefNotes` (`"auto"` = persona tự soát Brief, hoặc danh sách `{anchor,text}`), `poc.notes` (`"auto"` hoặc
  `{role,screen,target,text}`), `poc.shareTo`, `poc.guestNote`, `poc.allFix`, `approvePoc`. Viết persona MỚI cho
  mỗi đề bài: càng nhiều luật nghiệp vụ cụ thể càng thử được giới hạn của BA.

## Lệnh rời (khi muốn tự đóng vai ở một bước)

| Lệnh | Việc |
|---|---|
| `new --name --org --desc` / `use <projectId>` | tạo / chọn project |
| `say "<text>" [--attach "a.xlsx;b.xlsx"]` | gửi tin, chờ BA, in tin BA + widget đang chờ (lựa chọn đánh số, câu hỏi gộp, cổng Write) |
| `pick 1,3 [--other "…"]` / `batch '[1,"chữ",[2,"thêm"],null]'` / `state` | trả lời widget / xem lại |
| `write` · `brief` · `brief-note [--anchor "<cụm trong MỘT câu>"] --text` · `brief-send` · `approve-brief` | Write Requirement → Brief (lưu `brief_v*.txt`) |
| `perm` | tóm tắt bảng phân quyền + dòng không vai nào có quyền |
| `wait-poc [--revision]` · `retry [--scratch]` | chờ Spec + POC tới cổng (HTTP, không chụp) / thử lại bước hỏng |
| `poc-check [--shots]` | đi mọi vai × menu: lỗi JS lúc tải, kết quả tự kiểm, chữ từng màn → file |
| `poc-note --role --screen --target "<chữ>\|css:<sel>" --text` · `poc-note --general --screen --text` | ghim / ghi chú POC |
| `share --to "<tên>"` · `guest-note --screen --text` · `send-notes [--all-fix]` · `approve-poc` | chia sẻ, khách ghi chú, gửi Dev, nghiệm thu |
| `delivery status` · `delivery approve` · `delivery wait <bước> [--timeout s]` · `delivery retry` · `delivery mode-techlead` | các bước SAU POC trên Agent Dashboard (kiến trúc → sinh code → review → test) |

## Lưu ý môi trường

- Gateway aoai-farm cắt lời gọi > ~300s; subscription có hạn mức (HTTP 401). Thấy `FAILED` ở `wait-poc` thì
  đọc lỗi; đổi model của agent là đổi cấu hình DÙNG CHUNG — hỏi người dùng trước.
- Sau ghi chú Brief, BA có thể HỎI LẠI trong khung chat thay vì soạn ngay: autopilot cho persona trả lời (tối đa 6
  lượt, bấm "Write Requirement" khi cổng hiện) rồi chờ bản mới; vẫn không ra bản mới thì `report.md` ghi phát hiện
  "Brief CŨ" và autopilot DỪNG ở approve-brief (app cũng chặn). Trả lời BA rồi chạy tiếp bằng lệnh rời.
- Sau `approve-poc` muốn đi tới sinh code: `delivery mode-techlead` (máy chưa có URL khung Bosch) → `delivery approve` →
  `delivery wait ArchitectureDesign` → `delivery approve` → `delivery wait Implementation`. `delivery status` in cả
  cảnh báo ở cổng (code chưa kiểm, giả định nghiệp vụ). Hết hạn mức model (429) thì app tự chạy tiếp khi hạn mức mở lại.
- Link `share` gắn với một nhân viên THẬT trong danh bạ; xong test thì Revoke ở POC Review.
- Project test để lại trong DB dùng chung — đặt tên dễ nhận ra.
