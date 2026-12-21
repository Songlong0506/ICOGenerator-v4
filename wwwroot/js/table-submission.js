// ==== THẺ "CÁC LỰA CHỌN ĐÃ TÍCH" TRONG BONG BÓNG NGƯỜI DÙNG ====
// Lượt trả lời câu hỏi CHỌN NHIỀU ("Gửi các lựa chọn") là các chip đã tích nối bằng ", " — mà mỗi chip là cả
// một câu "<tên> — để <mục đích>", lại hay tự chứa dấu phẩy, nên ba lựa chọn đọc ra thành một dòng chạy dài
// không thấy đâu là ranh giới. Tin nhắn vẫn phải giữ nguyên là chữ (đó là thứ đi vào transcript cho BA/bản
// đồ bao phủ/bộ nhớ đọc), nên file này chỉ đổi CÁCH HIỂN THỊ: đọc <p> của bong bóng (nguồn duy nhất, ô "✎ sửa"
// cũng đọc nó), dựng một thẻ có cấu trúc ngay sau, rồi ẩn <p>. Không nhận ra khuôn ⇒ không làm gì, bong bóng
// vẫn là chữ như trước — phía an toàn.
//
// (Thẻ cho các lượt GỬI BẢNG phân quyền/báo cáo/màn hình đã gỡ: những lượt đó chỉ được sinh trước baseline
// migration v1 — DB cũ hơn phải dựng lại, xem docs/data-model.md#migration — nên không còn dữ liệu nào để dựng.)
(function () {
    "use strict";

    // ---------- Các lựa chọn đã tích (trả lời câu hỏi chọn nhiều) ----------
    // Tin nhắn tự nó KHÔNG tách ngược được: chip chứa ", " thì ", " không còn là ranh giới. Nên bong bóng
    // chở theo danh sách chip của lượt BA đứng ngay trước (`data-choices`, JSON) và ở đây ăn dần tin nhắn
    // từ đầu, thử chip dài nhất trước — đúng thuật toán của UserTurnOrigin.IsMadeOfChips ở server. Phần
    // đuôi không khớp chip nào là lời người dùng tự gõ ở ô "Ý khác" (requirements.js nối nó vào cuối).
    const PICK_SEP = ", ";
    // Một lựa chọn thì bong bóng chữ đọc vẫn gọn; bảng chỉ đáng dựng khi có thứ để tách ra.
    const PICK_MIN_ROWS = 2;

    function parsePicks(text, choices) {
        const ordered = Array.from(new Set(choices.map(c => String(c ?? "").trim()).filter(Boolean)))
            .sort((a, b) => b.length - a.length);
        if (!ordered.length) return null;

        const picked = [];
        let rest = text.trim(), typed = "";
        while (rest) {
            const chip = ordered.find(c => rest === c || rest.startsWith(c + PICK_SEP));
            if (!chip) { typed = rest; break; }
            picked.push(chip);
            rest = rest === chip ? "" : rest.slice(chip.length + PICK_SEP.length);
        }
        // Không chip nào khớp ⇒ đây là một câu tự gõ (hoặc lượt đã bị "✎ sửa" thành câu khác): để nguyên chữ.
        if (!picked.length || picked.length + (typed ? 1 : 0) < PICK_MIN_ROWS) return null;

        // Thứ tự "không chọn" theo thứ tự chip trên màn hình, không theo độ dài.
        const skipped = choices.map(c => String(c ?? "").trim()).filter(c => c && !picked.includes(c));
        return { picked, typed, skipped: Array.from(new Set(skipped)), total: ordered.length };
    }

    // "<tên> — để <mục đích>": vế đầu là thứ được chọn, vế sau là lý do — tách ra để mắt dò được theo tên.
    function pickCell(s) {
        const i = s.indexOf(" — ");
        if (i <= 0) return `<b>${escapeHtml(s)}</b>`;
        return `<b>${escapeHtml(s.slice(0, i))}</b><div class="tsub-sub">${escapeHtml(s.slice(i + 3))}</div>`;
    }

    function renderPicks(data) {
        const meta = [`${data.picked.length} / ${data.total} gợi ý`];
        if (data.typed) meta.push("1 ý tự nhập");

        const rows = data.picked.map(pickCell);
        if (data.typed) rows.push(`<span class="tsub-badge">Ý khác</span> ${escapeHtml(data.typed)}`);

        const body = `
            <table class="tsub-table" data-no-empty-row>
                <thead><tr><th>#</th><th>Lựa chọn · để làm gì</th></tr></thead>
                <tbody>${rows.map((cell, i) => `
                    <tr><td class="tsub-idx">${i + 1}</td><td>${cell}</td></tr>`).join("")}</tbody>
            </table>`
            + droppedBlock("Không chọn", data.skipped.map(s => s.split(" — ")[0]));

        return frame("☑️", "Các lựa chọn đã tích", meta, body);
    }

    function bubbleChoices(bubble) {
        try {
            const list = JSON.parse(bubble.dataset.choices || "null");
            return Array.isArray(list) ? list : null;
        } catch (e) { return null; }
    }

    // ---------- khung chung ----------

    function droppedBlock(label, items) {
        if (!items.length) return "";
        return `<div class="tsub-dropped"><span class="tsub-dropped-label">${escapeHtml(label)}:</span>${items
            .map(x => `<span class="tsub-chip tsub-struck">${escapeHtml(x)}</span>`).join("")}</div>`;
    }

    function frame(icon, title, meta, body) {
        return `
            <div class="tsub-card">
                <div class="tsub-head">
                    <span class="tsub-icon" aria-hidden="true">${icon}</span>
                    <div class="tsub-title">
                        <b>${escapeHtml(title)}</b>
                        <span class="tsub-meta">${meta.join(" · ")}</span>
                    </div>
                </div>
                <div class="tsub-body">${body}</div>
            </div>`;
    }

    // Dựng (hoặc dựng lại, sau "✎ sửa") thẻ cho một bong bóng người dùng. <p> vẫn ở nguyên chỗ — chỉ ẩn —
    // vì đó là nguồn ô sửa đọc lại.
    function enhance(bubble) {
        if (!bubble) return;
        const old = bubble.querySelector(":scope > .tsub-card");
        if (old) old.remove();
        bubble.classList.remove("has-table-card");

        const p = bubble.querySelector(":scope > p");
        if (!p) return;
        let html = null;
        try {
            const text = p.textContent || "";
            const choices = bubbleChoices(bubble);
            const picks = choices && parsePicks(text, choices);
            if (picks) html = renderPicks(picks);
        } catch (e) { console.error(e); }
        if (!html) return;

        p.insertAdjacentHTML("afterend", html);
        bubble.classList.add("has-table-card");
    }

    function enhanceAll(root) {
        (root || document).querySelectorAll(".req-msg.you").forEach(enhance);
    }

    window.TableSubmissionCard = { enhance, enhanceAll, parsePicks };

    if (document.readyState === "loading")
        document.addEventListener("DOMContentLoaded", () => enhanceAll());
    else
        enhanceAll();
})();
