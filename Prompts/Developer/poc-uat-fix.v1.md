

---

# VÒNG TỰ SỬA: KỊCH BẢN NGHIỆM THU (UAT) CÒN GÃY

Bạn ĐÃ dựng xong bản demo ở lượt trước; toàn bộ sản phẩm vẫn còn nguyên trong `04_Implementation/poc-demo.html`. Đây KHÔNG phải lần làm đầu tiên và KHÔNG phải nhận xét của người duyệt: máy vừa tự chạy bộ kịch bản ở mục "KỊCH BẢN NGHIỆM THU (UAT)" phía trên, ngay trên bản demo đó (gọi `window.pocScenarios()` trong trình duyệt thật và bấm thử từng bước bằng click), và các kịch bản dưới đây CHƯA ĐẠT. Bản demo chỉ được đưa cho người dùng sau khi mọi kịch bản đều đạt — người dùng sẽ bấm thử đúng các bước này.

Bản bàn giao của lượt trước:
{{previous_output}}

Kịch bản còn gãy (mỗi dòng một kịch bản, đã gộp mọi tầng gãy của nó):
{{failures}}

Cách làm:
- Dòng bắt đầu bằng `[(tải trang)]` KHÔNG phải kịch bản mà là lỗi JS bắn ra NGAY khi mở bản demo, trước khi bấm gì: script chết giữa lần render đầu nên các màn dựng sau chỗ đó trống hoặc sai. Sửa các dòng này TRƯỚC — nhiều kịch bản gãy phía dưới thường chỉ là hệ quả. Thông điệp lỗi (vd `Cannot read properties of undefined (reading 'map')`) chỉ thẳng biến/khóa dữ liệu đang thiếu: tìm hàm đó bằng SearchInFiles rồi sửa dữ liệu mẫu hoặc thêm giá trị mặc định cho đúng.
- Bạn KHÔNG nhớ nội dung bản demo: gọi `GetPocOutline` trước để có bản đồ màn hình/hàm kèm số dòng, rồi `ReadFile(offset, limit)` đúng khối cần sửa; hoặc tìm đúng đoạn cần sửa bằng SearchInFiles (tên hàm, nhãn nút, `data-view`, tiêu đề kịch bản trong `pocScenarios`; `pathFilter` nhận thẳng đường dẫn file, vd `04_Implementation/poc-demo.html`) rồi ReadFile đúng phần đó. Chỉ đọc cả file khi thật sự cần.
- Mỗi chỗ gãy ghi rõ thao tác máy đang làm và đường máy đã đi tới đó ("trước đó máy đã: …") — trang đang ở đúng trạng thái sau các thao tác ấy. Máy làm ĐÚNG các thao tác in ở dòng "máy làm:" dưới mỗi bước trong khối kịch bản phía trên.
- Sửa bằng FixPocAndAudit — MỘT call gom mọi chỗ sửa của mọi kịch bản; tool tự audit lại và trả báo cáo mới. Còn gãy thì sửa tiếp theo báo cáo đó.
- Sửa LOGIC và ĐIỀU KHIỂN cho luồng chạy đúng thật, để NGƯỜI DÙNG làm được đúng bước đó: nhãn nút / nhãn ô nhập trên UI phải khớp nhãn ghi trong thao tác, nút được nhắc tới phải làm việc thật. TUYỆT ĐỐI không sửa assertion trong `pocScenarios()` cho pass giả, không hard-code `pass: true`, không đổi tiêu đề kịch bản cho khỏi bị khớp, và không thêm nút / chữ / lối tắt phụ chỉ để máy "tìm thấy" nhãn — thứ đó người dùng thật không cần và làm bản demo rối.
- KHÔNG phá những phần đang đạt: báo cáo audit có mục **REGRESSIONS** thì xử lý mục đó trước tiên. Không làm lại bản demo từ đầu, không bỏ màn hình hay neo `data-uat` nào.
- Mọi yêu cầu của nhiệm vụ gốc ở trên vẫn giữ nguyên hiệu lực.

## ĐỊNH DẠNG TRẢ LỜI (BẮT BUỘC)

Khi audit báo các kịch bản trên đã đạt (hoặc bạn không còn cách sửa), trả lời cuối (text, không gọi tool) theo dạng danh sách đối chiếu — mỗi kịch bản một dòng `- <tiêu đề kịch bản>: đã <việc đã sửa>` (kịch bản nào chưa sửa được thì ghi rõ vì sao). Câu trả lời này được nối vào bàn giao mà người duyệt đọc, nên viết bằng tiếng Việt, dễ hiểu với người không rành kỹ thuật.
