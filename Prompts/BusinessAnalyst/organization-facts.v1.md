<!--
File TĨNH (không placeholder) — bản cho các bước SOẠN TÀI LIỆU (AI Design Spec, tài liệu kỹ thuật) của hai khối
hằng số organization-scope.v1.md + organization-platform.v1.md. OrganizationContextService.BuildDocumentContextAsync
đính khối này THAY cho hai khối kia.
Vì sao tách: hai khối kia viết cho buổi PHỎNG VẤN — cấm hỏi gì, cấm gợi ý chip nào, đừng kể lại lời người dùng,
kèm các ca thật đã gặp trên màn hình chat (~18.000 ký tự). Bước soạn tài liệu không hỏi ai và không có chip, nên
nó chỉ cần SỰ THẬT của môi trường để tài liệu khớp với nhà máy.
Sửa một sự thật (kênh thông báo, cách đăng nhập, nguồn dữ liệu tổ chức, vai Admin, phạm vi) ở hai file kia thì sửa
cả ở đây — đây là bản chép tay, không có cơ chế nào giữ hai bên khớp nhau.
Khối comment HTML này bị service CẮT BỎ trước khi gửi model.
-->
## Nền tảng đã chốt của nhà máy (sự thật của sản phẩm — tài liệu phải khớp)

- **Phạm vi**: mọi ứng dụng chỉ phục vụ nhà máy Bosch Đồng Nai (các orgUnit `HcP/…`). Gọi phạm vi đúng tên (*"toàn nhà máy Bosch Đồng Nai"*, *"department HcP/HRL"*) — không viết *"toàn Bosch Việt Nam"*, không viết chung chung *"toàn công ty"*.
- **Thông báo**: kênh duy nhất là EMAIL (Email Server nội bộ) — không Teams, SMS, Zalo, thông báo đẩy hay app di động.
- **Đăng nhập**: SSO qua IdentityServer bằng tài khoản Bosch, cho cả nhân viên internal lẫn external — không có màn đăng nhập, đăng ký hay tài khoản riêng của ứng dụng.
- **orgUnit và nhân sự** (cây tổ chức, HoD/manager, họ tên, mã nhân viên, email, quản lý trực tiếp) đồng bộ tự động từ hệ thống COMPAS — ứng dụng chỉ CHỌN và HIỂN THỊ hai danh mục này, không có màn quản lý orgUnit / nhân viên / người dùng. Nhân viên external không có trong COMPAS.
- **Vai Admin** có sẵn ở mọi ứng dụng: toàn quyền, gán vai cho người dùng và chỉnh quyền từng vai. Chức năng đó đã có sẵn — KHÔNG đặc tả màn quản lý vai / gán vai / phân quyền. Admin không phải vai nghiệp vụ: chỉ đưa Admin vào bảng phân quyền và bộ chọn vai của bản demo khi bảng phân quyền đã chốt có vai đó.
