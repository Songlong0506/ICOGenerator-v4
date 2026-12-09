// poc-frame.js — phần TRANG CHA nói chuyện với annotator trong iframe bản demo (poc-annotator.js), dùng chung
// cho POC Review (poc-review.js) và trang khách link chia sẻ (poc-share.js): chế độ ghim, đẩy pin ghi chú
// xuống iframe, nháy pin, "chỉ chỗ" từng bước hướng dẫn, và nhận message từ annotator.
//
// Vì sao một module chung: giao thức postMessage là MỘT (tên message phải khớp đúng những gì annotator gửi);
// hai bản sao thì lệch một chữ ở một trang là trang đó im lặng mất tính năng mà không có lỗi nào. Câu chữ
// "chỉ chỗ" cũng phải trùng để người gửi link và người nhận link nghe cùng một lời giải thích.
//
// Module KHÔNG biết bảng ghi chú hay URL nào: pin lấy qua callback `pins`, chọn phần tử / bấm pin báo ra qua
// `onPick` / `onPinClick`. Bảng ghi chú là việc của poc-notes.js, thao tác ghi là việc của trang gọi.
(function () {
    "use strict";

    // Chỉ chỗ TRƯỢT thì nói ra, đừng im lặng: im lặng để người dùng ngồi soi bản demo tìm một hiệu ứng không
    // bao giờ tới. Mỗi trạng thái là một việc khác nhau họ cần làm tiếp.
    const TOUR_HINT = {
        missing: "The demo has not marked a spot for this step — please look for it on the screen yourself.",
        unsupported: "This demo was built before step-by-step guidance existed, so it cannot point to the spot.",
        hidden: "The spot for this step appears only after you finish the previous steps."
    };

    function create(opts) {
        const frame = opts.frame;
        const pinModeBtn = opts.pinModeBtn;
        const pinModeIcon = pinModeBtn.querySelector("i");
        const uatList = opts.uatList || null;
        const locked = !!opts.locked;
        // Chữ của trạng thái TẮT là chữ server đã render lên nút. Đọc lại từ DOM chứ KHÔNG chép vào đây: một
        // nhãn viết ở hai chỗ thì đổi ở Razor xong, lần bấm tắt đầu tiên đã trả nút về nhãn cũ.
        const pinLabelOff = pinModeBtn.getAttribute("aria-label") || "";
        const pinTitleOff = pinModeBtn.title;

        let pinMode = false;
        let frameReady = false;
        let currentView = ""; // màn hình đang mở trong bản demo — mặc định của dropdown Screen trong popup
        let pendingTour = null; // <li> của bước vừa bấm "chỉ chỗ", chờ annotator trả lời tìm được hay không

        function post(msg) {
            if (frame.contentWindow) frame.contentWindow.postMessage(msg, "*");
        }

        // Khung demo nằm TRÊN bảng ghi chú / cột hướng dẫn: đọc xuống dưới là khung đã trôi khỏi màn hình, và
        // cú nháy pin hay khung tô sáng bên trong nó thành vô hình. Chỉ kéo khung về khi nó đã trôi qua mép
        // trên — còn nhìn thấy thì đừng giật trang dưới tay người dùng.
        function bringFrameIntoView() {
            if (frame.getBoundingClientRect().top < 0) {
                frame.scrollIntoView({ block: "start", behavior: "smooth" });
            }
        }

        function setPinMode(enabled) {
            // Khoá thì không có chế độ ghim: mọi ghi chú mới sẽ bị server từ chối, nên để người dùng đi hết một
            // vòng "bật ghim → click phần tử → gõ ghi chú" rồi mới báo lỗi là tệ nhất trong các cách nói không.
            if (locked) enabled = false;
            pinMode = enabled;
            post({ type: "poc-mode", enabled: pinMode });
            // Nút chỉ có icon: trạng thái nằm ở icon rỗng/đặc, nền xanh (CSS bám aria-pressed), aria-label cho
            // screen reader và title cho tooltip.
            pinModeBtn.setAttribute("aria-pressed", pinMode ? "true" : "false");
            pinModeBtn.setAttribute("aria-label", pinMode ? "Pinning — click to turn off" : pinLabelOff);
            pinModeBtn.title = pinMode ? opts.pinTitleOn : pinTitleOff;
            if (pinModeIcon) {
                pinModeIcon.classList.toggle("bi-pin-angle-fill", pinMode);
                pinModeIcon.classList.toggle("bi-pin-angle", !pinMode);
            }
        }

        // Pin chỉ cho ghi chú neo vào một phần tử; số trên pin = số # của dòng trong bảng.
        function pushPins() {
            if (frameReady) post({ type: "poc-comments", items: opts.pins() });
        }

        function focusPin(id) {
            bringFrameIntoView();
            post({ type: "poc-focus", id });
        }

        function clearTourHint() {
            if (uatList) uatList.querySelectorAll(".uat-step-hint").forEach(el => el.remove());
        }

        function showTourResult(status) {
            const li = pendingTour;
            pendingTour = null;
            clearTourHint();
            if (!li || status === "ok") return;

            const hint = document.createElement("div");
            hint.className = "uat-step-hint";
            hint.textContent = TOUR_HINT[status] || TOUR_HINT.missing;
            li.appendChild(hint);
        }

        if (locked) {
            pinModeBtn.disabled = true;
            pinModeBtn.title = opts.lockedTitle;
        }
        pinModeBtn.addEventListener("click", () => setPinMode(!pinMode));

        // "Chỉ chỗ": bấm chữ một bước → POC mở đúng màn hình + tô sáng phần tử của ĐÚNG bước đó. READ-ONLY:
        // annotator chỉ highlight, không tự thao tác. Cái đi xuống iframe là MÃ NEO của bước (data-anchor="2.3",
        // Razor in ra từ chỉ số gốc), không phải câu chữ: annotator tra [data-uat~="2.3"] mà agent dựng POC đã
        // khai báo, thay vì đoán phần tử từ tiếng Việt và khoanh nhầm.
        if (uatList) {
            uatList.addEventListener("click", function (e) {
                const stepText = e.target.closest(".uat-step-text");
                if (!stepText) return;
                const li = stepText.closest("li");
                const card = stepText.closest(".uat-scenario");

                // Nền nhạt trên bước vừa bấm, cùng màu khung tô sáng trong bản demo: nối "chỗ đang sáng bên kia"
                // với "câu đang đọc bên này".
                uatList.querySelectorAll(".uat-steps li.is-current").forEach(x => x.classList.remove("is-current"));
                if (li) li.classList.add("is-current");

                bringFrameIntoView();
                pendingTour = li || stepText;
                clearTourHint();
                post({ type: "poc-tour-step", screen: card?.dataset.screen || "", anchor: stepText.dataset.anchor || "" });
            });
        }

        window.addEventListener("message", function (e) {
            if (e.source !== frame.contentWindow || !e.data || typeof e.data !== "object") return;

            // Tên message phải khớp ĐÚNG những gì poc-annotator.js gửi. Mọi message từ annotator đều chứng tỏ
            // nó đã sẵn sàng (phòng khi poc-ready bị lỡ do race lúc load).
            frameReady = true;

            // Màn hình đang mở trong bản demo: annotator báo kèm poc-ready và mỗi lần đổi (poc-view).
            if (typeof e.data.view === "string") currentView = e.data.view;

            if (e.data.type === "poc-ready") {
                pushPins();
                post({ type: "poc-mode", enabled: pinMode });
            } else if (e.data.type === "poc-pick") {
                opts.onPick(e.data, currentView);
                setPinMode(false); // đã chọn xong phần tử — tắt để không click nhầm khi đang gõ
            } else if (e.data.type === "poc-exit-mode") {
                setPinMode(false);
            } else if (e.data.type === "poc-tour-result") {
                showTourResult(e.data.status);
            } else if (e.data.type === "poc-pin-click") {
                opts.onPinClick(e.data.id);
            }
        });

        return { pushPins, focusPin, currentView: () => currentView };
    }

    // Nạp danh sách ghi chú vào bảng; lỗi mạng/HTTP thì bảng rỗng chứ không treo trang.
    async function loadNotes(url, notes) {
        let list = [];
        try {
            const response = await fetch(url);
            list = response.ok ? await response.json() : [];
        } catch {
            list = [];
        }
        notes.setItems(list);
    }

    window.PocFrame = { create, loadNotes };
})();
