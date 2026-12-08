// Checklist học được của một vai (trang Agents/Checklist + popup trên màn Agents): mỗi bucket là một tab,
// bài học là một bảng có bộ lọc trạng thái + ô tìm. Thân popup được nạp bằng innerHTML nên script không tự
// chạy — agents.js gọi window.initChecklist(body) sau khi nạp; trang riêng tự gọi lúc tải.
// Tab đang mở được nhớ trong sessionStorage theo vai: lưu ở một tab ⇒ redirect ⇒ popup mở lại đúng tab đó.
(function () {
    function initChecklist(root) {
        const box = (root || document).querySelector('[data-checklist-tabs]');
        if (!box || box.dataset.ready === 'true') return;
        box.dataset.ready = 'true';
        box.classList.add('is-tabbed');

        const tabs = Array.from(box.querySelectorAll('.checklist-tab'));
        const panes = Array.from(box.querySelectorAll('.checklist-pane'));
        const storeKey = box.dataset.tabKey;

        function select(name, focus) {
            if (!tabs.some(t => t.dataset.tab === name)) name = tabs[0].dataset.tab;
            tabs.forEach(function (t) {
                const on = t.dataset.tab === name;
                t.classList.toggle('active', on);
                t.setAttribute('aria-selected', String(on));
                t.tabIndex = on ? 0 : -1;
                if (on && focus) t.focus();
            });
            panes.forEach(function (p) { p.hidden = p.dataset.pane !== name; });
            try { sessionStorage.setItem(storeKey, name); } catch (e) { /* chế độ riêng tư */ }
        }

        tabs.forEach(function (t, i) {
            t.addEventListener('click', function () { select(t.dataset.tab); });
            t.addEventListener('keydown', function (e) {
                let next = -1;
                if (e.key === 'ArrowRight') next = (i + 1) % tabs.length;
                else if (e.key === 'ArrowLeft') next = (i - 1 + tabs.length) % tabs.length;
                else if (e.key === 'Home') next = 0;
                else if (e.key === 'End') next = tabs.length - 1;
                if (next === -1) return;
                e.preventDefault();
                select(tabs[next].dataset.tab, true);
            });
        });

        // Bộ lọc của từng pane: chỉ ẩn/hiện dòng — dòng ẩn vẫn nằm trong form nên Save vẫn gửi đủ mọi mục.
        panes.forEach(function (pane) {
            const chips = Array.from(pane.querySelectorAll('.checklist-filter'));
            const search = pane.querySelector('.checklist-search');
            const rows = Array.from(pane.querySelectorAll('.checklist-row'));
            const empty = pane.querySelector('.checklist-empty-row');
            let filter = 'all';

            function apply() {
                const q = (search ? search.value : '').trim().toLowerCase();
                let shown = 0;
                rows.forEach(function (r) {
                    const ok = (filter === 'all' || r.dataset.status === filter)
                        && (!q || r.dataset.search.indexOf(q) !== -1);
                    r.hidden = !ok;
                    if (ok) shown++;
                });
                if (empty) empty.hidden = shown > 0;
            }

            chips.forEach(function (c) {
                c.addEventListener('click', function () {
                    filter = c.dataset.filter;
                    chips.forEach(function (x) { x.classList.toggle('active', x === c); });
                    apply();
                });
            });
            if (search) {
                search.addEventListener('input', apply);
                // Enter trong ô tìm không được submit form Save.
                search.addEventListener('keydown', function (e) { if (e.key === 'Enter') e.preventDefault(); });
            }
        });

        let saved = null;
        try { saved = sessionStorage.getItem(storeKey); } catch (e) { /* chế độ riêng tư */ }
        select(saved);
    }

    window.initChecklist = initChecklist;
    document.addEventListener('DOMContentLoaded', function () { initChecklist(document); });
})();
