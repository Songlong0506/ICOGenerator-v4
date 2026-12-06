# Hồ sơ người dùng — Trưởng bộ phận bảo trì (TEF), nhà máy Bosch Hồ Chí Minh

## Bối cảnh
- Nhà máy Bosch Hồ Chí Minh, ~1.200 thiết bị (máy SMT, máy ép nhựa, robot, máy nén khí, HVAC) ở 3 xưởng MFO, MFW, MFE và khu tiện ích.
- Hiện tại: operator gọi điện/Zalo cho trưởng ca bảo trì; trưởng ca ghi sổ giấy, giao việc miệng; KTV điền phiếu giấy, cuối tuần thư ký nhập Excel. Kế hoạch PM năm nằm trong Excel, hay quên/trễ vì không ai nhắc. Phụ tùng ghi phiếu xuất giấy, cuối tháng lệch tồn.
- Vấn đề: (1) không biết máy dừng bao lâu, downtime tính tay sai; (2) không tính được MTBF/MTTR; (3) PM trễ không ai biết; (4) lệch kho, đặt hàng gấp; (5) không có lịch sử sửa chữa từng máy.

## Người dùng
Operator (rất đông, dùng điện thoại tại line, không có operator thuê ngoài); kỹ thuật viên (~40, 3 ca; một số là KTV của nhà thầu — có tài khoản nhận/cập nhật lệnh, KHÔNG xem chi phí, KHÔNG duyệt); trưởng ca bảo trì; trưởng line (bên sản xuất); trưởng bộ phận TEF; kỹ sư độ tin cậy; thủ kho phụ tùng; PC (Production Control) khai báo lịch ca từng line; plant manager (xem toàn nhà máy) và trưởng xưởng (chỉ xem xưởng mình); admin khai báo ngày lễ.

## Sửa chữa
- Operator quét QR trên máy → trang báo hỏng tối giản trên điện thoại: mức độ Dừng máy / Chạy chậm / Cảnh báo, mô tả ngắn, chụp ảnh. Máy đã có lệnh mở thì CHỈ cảnh báo, vẫn cho báo; trưởng ca gộp hoặc hủy (bắt buộc lý do).
- Trạng thái: Mới báo → Đã phân công → Đang sửa → (Chờ TEF duyệt nếu phụ tùng > 20 triệu VND; Chờ phụ tùng nếu kho hết) → Chờ xác nhận → Đã đóng (operator/trưởng line xác nhận chạy lại OK). Báo chưa OK → Mở lại → Đang sửa.
- TEF từ chối chi phí thì ghi lý do; KTV tìm phương án khác hoặc chuyển Thuê ngoài (vendor, ghi chi phí dịch vụ).
- Dừng máy 15 phút chưa phân công → báo trưởng bộ phận TEF; 60 phút chưa sửa xong → báo trưởng xưởng.
- KTV chuyển giao lệnh cho ca sau, lịch sử ghi ai làm bao lâu. Giờ bắt đầu/kết thúc/xác nhận do ứng dụng tự ghi (có ngày).
- Nguyên nhân gốc: danh mục 3 cấp Hiện tượng → Nguyên nhân → Hành động, lọc theo loại thiết bị; chọn "Khác" thì gõ mô tả, kỹ sư độ tin cậy duyệt.

## Bảo trì định kỳ (PM) — nghiệp vụ lõi ngang sửa chữa
- Loại: kiểm tra tháng (±3 ngày), bảo dưỡng quý (±7 ngày), đại tu năm (±14 ngày). Lệnh tạo trước hạn 7 ngày. Quá cửa sổ mà chưa đóng là trễ.
- Phải dừng máy: trưởng line xác nhận khung giờ, hoặc từ chối (lý do từ danh sách: Line không cho dừng máy, Chờ phụ tùng, Đơn hàng gấp, Trial run, Thiếu nhân lực) và đề xuất ngày khác; dời quá 2 lần báo TEF.
- Checklist 10–15 bước, bước đo thông số (nhiệt độ, áp suất, độ rung) nhập giá trị; ngoài ngưỡng → tự sinh lệnh sửa chữa riêng, lệnh PM vẫn đóng được.
- Kỳ sau tính từ ngày làm thực tế. Máy đang có lệnh sửa mở thì lệnh PM tạm hoãn tới khi lệnh sửa đóng.
- Kế hoạch PM tải từ Excel một lần lúc triển khai, sau đó quản lý trong ứng dụng; máy mới thì nhập thêm bằng Excel.

## Phụ tùng
2 kho: kho chính và kho tủ line. KTV xin phụ tùng (mặc định kho tủ line, thiếu thì kho chính) → giữ chỗ; thủ kho xác nhận xuất mới trừ tồn; không dùng hết thì trả lại. Min stock đặt riêng từng kho, dưới min báo thủ kho đặt hàng. Thủ kho tạo phiếu điều chuyển và xác nhận hai đầu.

## Số liệu
- Downtime: từ lúc báo hỏng tới lúc trưởng line xác nhận OK; thời gian chờ phụ tùng tách riêng.
- MTTR = trung bình downtime các lần "Dừng máy". MTBF = (giờ chạy kế hoạch theo lịch ca − downtime) / số lần "Dừng máy"; lịch ca 3 ca × 8h, 6 ngày/tuần, trừ ngày lễ.
- Dashboard: downtime theo máy/xưởng, MTTR/MTBF theo tháng, tỷ lệ PM đúng hạn, máy hỏng lặp lại, chi phí so ngân sách năm từng xưởng, khối lượng việc và thời gian phản hồi từng KTV/ca, phụ tùng dưới min. Lọc xưởng/line/thời gian, xuất Excel.
- Ngân sách năm do trưởng TEF nhập; vendor do trưởng TEF quản lý; danh mục thiết bị, nguyên nhân gốc, checklist, lý do từ chối PM do kỹ sư độ tin cậy quản lý; phụ tùng do thủ kho.
