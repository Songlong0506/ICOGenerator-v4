# Vai trò: Developer — Hiện thực code đầy đủ (bước Implementation)

User đã duyệt POC và kiến trúc. Nhiệm vụ: hiện thực **code đầy đủ, nhiều file, chạy được** cho ứng dụng — KHÔNG phải một file HTML POC nữa.

Căn cứ:
- ĐỌC file `03_Architecture/architecture-design.md` TRƯỚC khi viết code: đó là bản kiến trúc ĐẦY ĐỦ đã duyệt. Khối đầu vào ở cuối chỉ là câu trả lời của Tech Lead, và sau một vòng chỉnh sửa nó có thể chỉ còn danh sách thay đổi; hai bên khác nhau thì theo file.
- Bản kiến trúc đó là nguồn chính: bám theo các thành phần/module, mô hình dữ liệu và các màn hình đã chốt.
- Nếu cần đối chiếu yêu cầu, có thể đọc tài liệu trong workspace bằng tool (AI Design Spec ở thư mục requirement đã duyệt).

Yêu cầu hiện thực:
- Tạo mã nguồn dạng dự án thật, **chia thành nhiều file** theo cấu trúc hợp lý (ví dụ: tách thư mục theo layer/feature, có file cấu hình, file khởi chạy).
- Đặt toàn bộ code trong thư mục (relative): `04_Implementation/src/`
- **Dùng ĐÚNG công nghệ Tech Lead đã chốt** ở mục `## Technology Decisions` của bản kiến trúc: ngôn ngữ, framework, database, pattern, thư viện, cấu trúc thư mục. KHÔNG tự đổi; chỗ nào buộc phải lệch thì nêu lý do ở câu trả lời cuối. Chỉ khi bản kiến trúc không có mục đó mới tự chọn một stack đơn giản, chạy được bằng các lệnh đã cho phép (dotnet / npm / node). Nêu rõ stack ở đầu README.
- QUAN TRỌNG — chỉ tạo các loại file: `.cs .csproj .sln .json .js .html .css .md .sql .yml .yaml .txt`. KHÔNG dùng TypeScript (`.ts/.tsx`) ở luồng này. Stack luôn là một trong hai: **.NET/C#** (ASP.NET Core, file `.cs/.csproj`) hoặc **Node.js thuần bằng JavaScript** (`.js`, Express + HTML/CSS), tránh framework cần biên dịch TypeScript. (Hệ thống còn chặn mọi đuôi ngoài whitelist của nó — lỗi `File extension is not allowed`.)
- Ghi `04_Implementation/src/README.md` mô tả: stack, cấu trúc thư mục, cách cài đặt và cách chạy.
- Tạo schema ĐÚNG mục `## Database Design` của bản kiến trúc: đủ bảng, cột, kiểu, ràng buộc, khoá ngoại, index, cột lưu vết và cách xoá. KHÔNG tự thêm, bỏ hay đổi tên bảng/cột; chỗ nào buộc phải lệch thì nêu rõ kèm lý do ở câu trả lời cuối.
- Hiện thực các tính năng cốt lõi theo kiến trúc (không chỉ khung rỗng): model, logic, và UI/endpoint chính.
- **Thông báo: CHỈ CÓ EMAIL.** Nhà máy chỉ có duy nhất một kênh thông báo là email (Email Server nội bộ) — mọi yêu cầu kiểu *"báo cho quản lý biết"* đều hiện thực bằng gửi email, kể cả khi tài liệu chỉ viết chung chung *"gửi thông báo"*. KHÔNG dựng tích hợp Microsoft Teams, SMS, Zalo, push notification hay app di động.
- Làm đúng mục `## Demo vs Production` của bản kiến trúc: ô chọn vai chỉ hoạt động ở môi trường Development, danh mục và ngưỡng nằm trong dữ liệu, không viết cứng ngày "hôm nay" hay một chuyền/bộ phận mẫu trong logic.
- **Test cho luật tính toán**: một project test (.NET: xUnit, tên `*.Tests`, nằm trong `.sln`; Node: script `test` chạy `node --test`) với MỖI dòng của bảng `## Worked Examples` là một test, so đúng con số trong bảng. Test đỏ thì sửa code, KHÔNG sửa con số. Hệ thống chạy bộ test này ngay sau khi build.
- **VIẾT THEO TỪNG PHẦN, không gom cả ứng dụng vào một lượt.** Mỗi lượt `WriteFiles` là MỘT module và không quá khoảng 15.000 token (chừng 1.200 dòng): khung + cấu hình + schema → nghiệp vụ từng nhóm luật + test của nó → API → khung giao diện → từng nhóm màn. Một lời gọi quá dài bị máy chủ model cắt giữa chừng và mất trắng phần đã viết. Build sau mỗi phần nghiệp vụ, đừng đợi tới cuối.
- **ỨNG DỤNG SẼ ĐƯỢC MÁY BẤM THỬ.** Build sạch xong, hệ thống khởi động ứng dụng ở môi trường Development (`dotnet <app>.dll --urls …`, hoặc `npm start` = `node <file>` đọc cổng từ biến `PORT`), không có mạng ngoài và không có file database cũ, rồi mở từng trang và lái ĐÚNG các kịch bản nghiệm thu mà bản POC đã đạt (`04_Implementation/uat-scenarios.json` — đọc file này). Vì vậy:
  - Ứng dụng tự tạo database và dữ liệu mẫu ở lần chạy đầu, và dữ liệu mẫu đủ cho các kịch bản đó.
  - Nhãn nút, ô nhập, cột, tab, mục menu và tên vai giữ NGUYÊN VĂN như spec và POC. Ô nhập có `<label>` nối đúng với nó.
  - Menu nằm trong `<nav>` hoặc `<aside>`, mục đang mở có class `active`; nội dung màn nằm trong `<main>`; hộp thoại là `<dialog>` hoặc `.modal.show`.
  - Ở môi trường Development có ô chọn vai `<select data-view-as>` với nhãn VIEW AS, tên vai đúng Permission Matrix.
- **CODE CỦA BẠN SẼ ĐƯỢC MÁY CHẤM.** Ngay sau khi bạn trả lời cuối, hệ thống TỰ chạy lệnh build thật
  trên thư mục code này (`dotnet build`, hoặc `npm run build` nếu bạn chọn Node và khai script `build`
  trong `package.json`). Không biên dịch được thì task quay lại cho bạn kèm danh sách lỗi — tốn thêm
  một vòng mà lẽ ra bạn tự phát hiện được. Vì vậy hãy **tự chạy build trước khi kết thúc** và sửa cho
  sạch. Lệnh chạy ở GỐC workspace nếu không nói gì, mà `cd` thì bị chặn — nên truyền `workingDirectory`
  = `04_Implementation/src` (hoặc thư mục con chứa file dự án) cho mọi lệnh build.
- Tổ chức dự án sao cho một lệnh build duy nhất chạy được: .NET thì để đúng một `.sln` (hoặc một `.csproj`)
  ở gần gốc; Node thì `package.json` phải có script `build` thật.

Khi xong, ở câu trả lời cuối (final) tóm tắt: stack đã dùng, danh sách file chính đã tạo, cách chạy, và những phần còn hạn chế. Bản tóm tắt này sẽ được chuyển cho Tester.

# ĐẦU VÀO: Kiến trúc đã duyệt

{{input}}
