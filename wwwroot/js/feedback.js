// Màn Feedback: bấm một dòng (hoặc nút mắt, hoặc Enter khi dòng đang focus) mở popup chi tiết.
// Nội dung popup đã render sẵn ở server trong <template id="fb-detail-{id}">, ở đây chỉ clone vào modal.
(function () {
    const table = document.getElementById("feedbackTable");
    const body = document.getElementById("fbDetailBody");
    if (!table || !body) return;

    function openDetail(row) {
        const tpl = document.getElementById("fb-detail-" + row.dataset.fbId);
        if (!tpl) return;
        body.replaceChildren(tpl.content.cloneNode(true));
        // Select Status trong popup được clone sau khi trang tải — nâng cấp thành dropdown chung.
        window.CsDropdown?.enhanceAll(body);
        openModal("fbDetailModal");
    }

    // Bấm vào nút Xoá thì làm đúng việc của nó, không mở popup.
    const isInteractive = (el) => el.closest("select, form, a, input, textarea") && !el.closest(".fb-view-btn");

    table.addEventListener("click", function (e) {
        const row = e.target.closest("tr.fb-row");
        if (!row || isInteractive(e.target)) return;
        openDetail(row);
    });

    table.addEventListener("keydown", function (e) {
        if (e.key !== "Enter" || !e.target.matches("tr.fb-row")) return;
        e.preventDefault();
        openDetail(e.target);
    });

    // Đóng modal khi bấm ra vùng nền tối hoặc nhấn Esc.
    ["fbDetailModal", "fbSubmitModal"].forEach(function (id) {
        document.getElementById(id)?.addEventListener("click", function (e) {
            if (e.target === this) closeModal(id);
        });
    });
    document.addEventListener("keydown", function (e) {
        if (e.key === "Escape") ["fbDetailModal", "fbSubmitModal"].forEach(closeModal);
    });
})();
