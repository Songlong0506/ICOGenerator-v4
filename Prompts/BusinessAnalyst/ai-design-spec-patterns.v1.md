<!--
Khối đính vào prompt sinh AI Design Spec, ngay sau "Bản thiết kế UX": cách đặc tả RIÊNG của từng dạng màn.
SpecPatternGuide chỉ lấy các mục `## <dạng màn>` mà bản thiết kế của dự án THẬT SỰ có — dự án không có màn lịch
thì model không phải đọc cách đặc tả màn lịch. Trước đây cả bảy đoạn nằm cố định trong ai-design-spec.v1.md.
Tên mục PHẢI là đúng giá trị UxPattern (`list-detail`, `master-data`…): mục mang tên khác không bao giờ được chọn
(SpecPatternGuideTests chặn). Dạng màn không có mục ở đây (list, detail, dashboard, report…) dùng luật chung của
mục 6 trong ai-design-spec.v1.md.
Khối comment HTML này bị cắt bỏ trước khi gửi model.
-->
## master-data
Màn dạng **danh mục gom tab** (`master-data`): mỗi danh mục một tab — các cột (thông tin của một giá trị), thông tin nào không được trùng, giá trị bị NGỪNG DÙNG (Active/Inactive) chứ không xoá, có cấm ngừng dùng khi giá trị đang được bản ghi khác dùng không, và những ô chọn nào ở màn nghiệp vụ lấy giá trị từ danh mục này.

## queue
Màn dạng **hàng chờ** (`queue`): những việc nào hiện (trạng thái nào, của ai), "chờ từ" ngày nào và ngưỡng sắp/quá hạn (SLA) nếu nghiệp vụ có, thứ tự (chờ lâu nhất trước), có xử lý hàng loạt không, và số việc đang chờ hiện trên menu.

## list-detail
Màn dạng **danh sách + chi tiết** (`list-detail`): nêu cột của danh sách (ít cột — mã + tên + trạng thái đủ để chọn), và khung chi tiết của dòng đang chọn hiện gì (các nhóm thông tin, lịch sử) cùng nút nào đặt ở đầu khung; dòng nào được chọn sẵn khi mở màn.

## wizard
Màn dạng **nhập liệu nhiều bước** (`wizard`): liệt kê từng BƯỚC theo thứ tự — tên bước (tiếng Anh, ngắn), các trường của bước đó, điều kiện để sang bước kế (validation của bước) — và bước cuối là xem lại toàn bộ trước khi gửi; nêu bấm gửi xong thì bản ghi ở trạng thái nào, quay về màn nào.

## calendar
Màn dạng **lịch** (`calendar`): nêu bản ghi đặt lên lịch theo trường ngày nào (một ngày hay từ–đến), chữ hiện trên mỗi mục (vd giờ + tên phòng), màu theo trạng thái, bấm một mục mở gì (khung chi tiết kèm các nút thao tác), bấm một ngày trống làm gì (mở form tạo sẵn ngày đó hay không), và tháng mở đầu.

## library
Màn dạng **thư viện tra cứu** (`library` — người chỉ đọc tìm và đọc tài liệu) KHÔNG đặc tả như một bảng: không có "cột bảng", không có nút tạo/sửa/duyệt. Thay vào đó nêu đủ bốn thứ để bản demo tự dựng đúng: (1) **Phạm vi** — chỉ những bản ghi ở trạng thái nào hiện ra (vd chỉ bản ở trạng thái `Available`), bản cũ/nháp không hiện; (2) **Tìm và lọc** — ô tìm theo những thông tin nào, các bộ lọc theo NHÓM của tài liệu: chiều nào là CÂY phân cấp (đơn vị tổ chức cha → con: lọc bằng cây có ô chọn, chọn cha là chọn cả nhánh) và chiều nào là danh sách phẳng (dropdown); (3) **Thẻ** — mỗi thẻ hiện gì: tiêu đề (tên tài liệu), 1–2 dòng phụ (đơn vị, mã), ngày cập nhật; (4) **Trang đọc** — bấm thẻ mở nội dung dạng TÀI LIỆU (hộp thoại lớn hoặc trang chi tiết chỉ đọc): đầu trang là các thông tin định danh, rồi từng PHẦN nội dung theo đúng thứ tự người đọc cần, không có nút sửa.
