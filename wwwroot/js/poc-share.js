// poc-share.js — trang xem bản demo dành cho NGƯỜI ĐƯỢC GỬI LINK (không có tài khoản).
// Cùng cơ chế với poc-review.js (annotator chạy trong iframe, nói chuyện với trang cha qua postMessage;
// mọi thao tác GHI đi từ trang cha) và CÙNG bảng ghi chú (poc-notes.js), nhưng rút gọn còn đúng những gì
// khách cần: xem, góp ý (Add Note hoặc ghim) vào bản nháp của riêng mình, xoá bản nháp, Send Note để gửi
// bản nháp cho đội dự án, theo dõi trạng thái góp ý đã gửi. Bảng chỉ có góp ý của CHÍNH link này (server
// lọc). Không gửi thẳng cho Dev, không điều khiển quy trình.
(function () {
    "use strict";

    const root = document.getElementById("pocShareRoot");
    const frame = document.getElementById("pocFrame");
    if (!root || !frame || !window.PocNotes || !window.PocFrame) return;

    const commentsUrl = root.dataset.commentsUrl;
    const addUrl = root.dataset.addUrl;
    const sendUrl = root.dataset.sendUrl;
    // URL xoá dựng từ template Razor (id = Guid rỗng) — không chép cấu trúc route vào JS.
    const deleteUrlTemplate = root.dataset.deleteUrlTemplate || "";
    const EMPTY_GUID = "00000000-0000-0000-0000-000000000000";
    const sendBox = root.querySelector(".poc-route-req");
    const sendBtn = document.getElementById("pocGuestSendBtn");
    const sendHint = document.getElementById("pocGuestSendHint");

    const antiForgery = document.querySelector('#pocCommentForm input[name="__RequestVerificationToken"]');
    const nameEl = document.getElementById("pocGuestName");
    const notesRoot = root.querySelector(".poc-notes-table-root");
    // Add Note bị khoá từ server (bản demo đã nghiệm thu) — cùng cờ partial đã dùng để render nút.
    const locked = !!notesRoot.querySelector("[data-notes-add][disabled]");

    // Link cũ (chưa ghi người nhận) mới hỏi tên. Tên đó được nhớ trong máy họ: một buổi nghiệm thu có nhiều góp ý liên tiếp, bắt gõ lại tên
    // mỗi lần là cách nhanh nhất để họ bỏ cuộc giữa chừng.
    const NAME_KEY = "poc-share-guest-name";

    // ===== Bảng ghi chú — CÙNG module với POC Review (poc-notes.js), chế độ khách =====
    const notes = window.PocNotes.create({
        root: notesRoot,
        guest: true,
        locked,
        currentView: () => demo.currentView(),

        async onSubmit(p) {
            const fd = new FormData();
            fd.append("guestName", p.guestName);
            fd.append("pageView", p.pageView);
            fd.append("elementLabel", p.elementLabel);
            fd.append("elementPath", p.elementPath);
            fd.append("xPercent", String(p.xPercent));
            fd.append("yPercent", String(p.yPercent));
            fd.append("comment", p.comment);
            if (antiForgery) fd.append("__RequestVerificationToken", antiForgery.value);

            let response;
            try {
                response = await fetch(addUrl, { method: "POST", body: fd });
            } catch {
                throw new Error("Could not send the note — check your connection and try again.");
            }
            if (!response.ok) throw new Error(await response.text().catch(() => "") || "Could not send the note.");

            if (nameEl) {
                try { localStorage.setItem(NAME_KEY, p.guestName); } catch { /* chế độ riêng tư: không nhớ tên, không sao */ }
            }
            return await response.json();
        },

        // Bấm một dòng có pin → nháy pin tương ứng trong bản demo.
        onFocus(item) {
            demo.focusPin(item.id);
        },

        // Delete chỉ có ở bản nháp chưa gửi (server tính CanWithdraw) ⇒ luôn là xoá thật.
        async onWithdraw(item) {
            if (!window.confirm("Delete this note? It has not been sent, so the project team will never see it.")) return false;
            const fd = new FormData();
            if (antiForgery) fd.append("__RequestVerificationToken", antiForgery.value);
            try {
                const response = await fetch(deleteUrlTemplate.replace(EMPTY_GUID, item.id), { method: "POST", body: fd });
                if (response.ok) return true;
                showSendHint(await response.text().catch(() => "") || "Could not delete the note.", false);
            } catch {
                showSendHint("Could not delete the note — check your connection and try again.", false);
            }
            return false;
        },

        onChange() {
            demo.pushPins();
            refreshSendButton();
        }
    });

    // ===== Khung demo + "chỉ chỗ" — CÙNG module với POC Review (poc-frame.js) =====
    const demo = window.PocFrame.create({
        frame,
        pinModeBtn: document.getElementById("pinModeBtn"),
        uatList: document.getElementById("uatList"),
        locked,
        pinTitleOn: "Pinning — click an element in the demo to leave a note (click again or press Esc to turn off)",
        lockedTitle: "The demo has been finalized — contact the project team if you have more feedback",
        pins: () => notes.pins(),
        onPick: (data, view) => notes.openAdd(data, view),
        onPinClick: id => notes.highlight(id)
    });

    const loadComments = () => window.PocFrame.loadNotes(commentsUrl, notes);

    function draftCount() {
        return notes.items().filter(c => c.status === "GuestDraft").length;
    }

    function showSendHint(text, ok) {
        if (!sendHint) return;
        sendHint.textContent = text || "";
        sendHint.classList.toggle("poc-route-ok", !!ok);
    }

    // Nút chỉ hiện khi còn bản nháp, nhãn mang số góp ý sẽ đi — như nút gửi của POC Review.
    function refreshSendButton() {
        if (!sendBox || !sendBtn) return;
        const n = draftCount();
        sendBox.hidden = n === 0;
        sendBtn.innerHTML = `<i class="bi bi-send" aria-hidden="true"></i> Send Note (${n})`;
    }

    if (sendBtn) {
        sendBtn.addEventListener("click", async function () {
            const n = draftCount();
            if (!n) return;
            if (!window.confirm(`Send ${n} note(s) to the project team? Once sent, they can no longer be deleted.`)) return;

            const fd = new FormData();
            if (antiForgery) fd.append("__RequestVerificationToken", antiForgery.value);
            sendBtn.disabled = true;
            try {
                const response = await fetch(sendUrl, { method: "POST", body: fd });
                if (!response.ok) {
                    showSendHint(await response.text().catch(() => "") || "Could not send the note.", false);
                } else {
                    const result = await response.json();
                    showSendHint(`Sent ${result.sent} note(s) to the project team.`, true);
                }
            } catch {
                showSendHint("Could not send the note — check your connection and try again.", false);
            } finally {
                sendBtn.disabled = false;
            }
            // Nạp lại từ server: trạng thái sau khi gửi là của server (Draft → Waiting), không tự đoán ở đây.
            await loadComments();
        });
    }

    // Ô tên chỉ có với link cũ chưa ghi người nhận — link mới đã mang sẵn tên ("Send to").
    if (nameEl) {
        try {
            const saved = localStorage.getItem(NAME_KEY);
            if (saved) nameEl.value = saved;
        } catch { /* không đọc được localStorage thì chỉ là phải gõ lại tên */ }
    }

    loadComments();
})();
