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

## gallery
Màn dạng **lưới thẻ để duyệt/chọn** (`gallery` — chợ, cửa hàng, đặt chỗ) KHÔNG đặc tả như một bảng: không có "cột bảng", mã bản ghi không đứng đầu. Nêu: (1) **Thẻ** — trường làm ảnh bìa (ảnh/tệp; không có thì ô giữ chỗ theo danh mục), tiêu đề, MỘT con số nổi bật (giá, số chỗ còn), trạng thái, 1–2 thông tin phụ (tình trạng, người bán, điểm hẹn); (2) **Tìm và lọc** — ô tìm theo những thông tin nào, bộ lọc nhanh theo NHÓM nào (danh mục, tình trạng); (3) **Hành động trên thẻ** — nút nào hiện ngay trên thẻ ở trạng thái nào (giữ hàng, đặt, nhắn người bán), bấm vào thẻ mở gì (trang/hộp thoại chi tiết); (4) **Phạm vi theo vai** — ai thấy bản ghi ở trạng thái nào, tab "của tôi" cho người đăng nếu có.

## feed
Màn dạng **dòng bài đăng** (`feed` — mạng xã hội, cộng đồng, bảng tin nội bộ) KHÔNG đặc tả như một bảng: không có "cột bảng". Nêu: (1) **Thẻ bài** — trường nội dung, người đăng, giờ đăng (hiện "2 giờ trước"), ai được xem (biểu tượng), ảnh (tối đa mấy ảnh), nhóm/trang nơi bài đăng, bài được chia sẻ lồng bên trong; (2) **Tương tác** — các loại cảm xúc, bình luận (lồng mấy cấp, hiện sẵn mấy bình luận), chia sẻ đi đâu; (3) **Đầu dòng** — ô "What's on your mind?" mở form đăng bài, dải story nếu có; (4) **Phạm vi và thứ tự** — bài ở trạng thái nào thì hiện (bài bị gỡ / ẩn tạm không hiện với người xem thường), bài ghim / tin chính thức đứng đầu bao lâu, mới nhất trước; (5) **Menu "…" của bài** — báo cáo, lưu, ẩn cho mọi người; sửa, xoá, đổi quyền xem chỉ cho người đăng.

## chat
Màn dạng **nhắn tin** (`chat` — Messenger, chat nhóm) KHÔNG đặc tả như một bảng: nêu (1) **Danh sách hội thoại** — gom tin theo gì (hội thoại / nhóm chat / người nhận), mỗi dòng hiện gì (tên, tin cuối, giờ, chấm chưa đọc), thứ tự (hội thoại có tin mới nhất trước), ô tìm; (2) **Luồng tin** — tin của tôi bên phải, tin người khác bên trái kèm ảnh đại diện (tên người gửi trong chat nhóm), mốc ngày, trạng thái Đã xem nếu có; (3) **Soạn tin** — gửi chữ / ảnh, Enter để gửi; (4) **Hành động trên một tin** (thu hồi, báo cáo) và trên hội thoại (thêm thành viên, rời nhóm); (5) trên điện thoại danh sách và luồng tin là hai màn có nút quay lại.

## profile
Màn dạng **trang cá nhân** (`profile`) KHÔNG đặc tả như một trang chi tiết nhãn/giá trị: nêu (1) **Đầu trang** — ảnh bìa, ảnh đại diện, tên, dòng phụ (chức danh · phòng ban · nơi làm); (2) **Nút** theo quan hệ với người xem (Thêm bạn bè / Đã gửi lời mời / Nhắn tin / Sửa hồ sơ của chính mình); (3) **Tab** — Giới thiệu và các danh sách của người đó (bài đã đăng, bạn bè, nhóm, ảnh); (4) **Tìm người** — danh bạ để mở trang của người khác.

## notifications
Màn dạng **hộp thông báo** (`notifications` — cái chuông) KHÔNG đặc tả như một bảng: nêu (1) **Dòng thông báo** — biểu tượng (ảnh đại diện người gây ra hoặc biểu tượng theo loại), tiêu đề, nội dung ngắn, giờ ("2 giờ trước"), chấm chưa đọc; (2) **Phạm vi** — chỉ thông báo của chính người xem, mới nhất trước; (3) **Đọc** — tab Tất cả / Chưa đọc, bấm một thông báo là đã đọc và mở thứ nó nói tới, "Đánh dấu tất cả đã đọc"; (4) **Hành động** trên một thông báo nếu có (khiếu nại cảnh cáo…), và số chưa đọc trên chuông ở thanh trên cùng.

## station
Màn dạng **trạm làm việc tại chỗ** (`station` — tablet ở line/máy, kiosk ở quầy) KHÔNG đặc tả như một bảng hay danh sách: nêu (1) **Bản ghi của thiết bị** — trạm làm việc với MỘT bản ghi nào (line, máy, quầy), chọn nó ra sao ở đầu màn (thiết bị gắn cố định một line: chọn một lần); (2) **Dải trạng thái** — trạng thái hiện tại thật to, tô màu theo trạng thái (chạy xanh / dừng đỏ / chờ vàng…), thời gian đã ở trạng thái đó; (3) **Vài con số lớn** — 2–4 thông tin người đứng máy cần thấy từ 1–2 m (lệnh đang chạy, kế hoạch / đã làm, tiến độ %); (4) **Nút cực to** — các việc tại chỗ (≤ 6), việc nào chỉ hiện ở trạng thái nào (Báo dừng khi đang chạy, Máy chạy lại khi đang dừng), việc nào mở hộp chọn bằng chạm (chọn lý do theo nhóm, bàn phím số) thay vì gõ chữ.

## display
Màn dạng **màn hiển thị treo tường** (`display` — TV andon, bảng điều phối) KHÔNG có nút thao tác: nêu (1) **Ô** — mỗi bản ghi một ô lớn, chữ trên ô (tên line/máy + 1–2 con số), màu nền theo từng trạng thái; (2) **Đồng hồ** — ô đang ở trạng thái cần chú ý (dừng, leo thang) hiện thời gian đã trôi kể từ lúc vào trạng thái đó, đếm từ trường ngày giờ nào; (3) **Gom nhóm** — ô gom theo khu/công đoạn nào nếu có; (4) **Cập nhật** — tự cập nhật khi dữ liệu đổi, ô leo thang nhấp nháy; có chế độ toàn màn hình để treo TV (không menu, không thanh trên cùng).

## tree
Màn dạng **cây phân cấp** (`tree` — sơ đồ tổ chức, cây đơn vị): nêu trường CHA mà cây đứng trên (bản ghi không có cha là gốc, có thể nhiều gốc), mỗi nút hiện gì (tên + 1–2 dòng phụ như chức danh, người phụ trách, trạng thái), cây mở sẵn tới cấp nào, bấm một nút mở gì (khung chi tiết kèm các nút thao tác), thêm bản ghi con dưới một nút làm thế nào (nút Add trên thanh công cụ chọn cha, hay điền sẵn cha từ nút đang chọn), và chuyển cha (di chuyển nhánh) có được phép không — được thì cấm chọn chính nó hay con cháu của nó làm cha.

## timeline
Màn dạng **dòng thời gian** (`timeline` — Gantt, lộ trình): nêu trường NGÀY BẮT ĐẦU và NGÀY KẾT THÚC của mỗi thanh (bản ghi thiếu ngày kết thúc thì hiện thế nào), trục mặc định theo tuần hay tháng và khoảng mở đầu, các thanh gom thành làn theo trường nào (người phụ trách, dự án cha) nếu có, chữ trên thanh, màu theo trạng thái, vạch "hôm nay", bấm một thanh mở gì, và luật về ngày (kết thúc không trước bắt đầu, có được chồng lên thanh khác cùng làn không).

## graph
Màn dạng **sơ đồ quan hệ** (`graph`): nêu nút là bản ghi của đối tượng nào (và đối tượng được tham chiếu có hiện thành nút không), đường nối đến từ trường tham chiếu nào và mang nghĩa gì (A *phụ thuộc* B, A *báo cáo cho* B — có chiều thì nêu chiều mũi tên), chữ trên nút, màu theo trạng thái hay theo loại, bấm một nút thì làm nổi các nút kề và mở gì. Màn này CHỈ để nhìn — tạo/sửa quan hệ nằm ở form của màn nhà.
