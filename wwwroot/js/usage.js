// Phân trang phía client cho các bảng Usage do site.js (BoschPager) đảm nhiệm qua [data-paginate];
// file này lo tooltip cho biểu đồ, tab By Model / By Department / By Project và mở/đóng bảng cây của tab By Department.

// Biểu đồ theo tháng: nút chuyển thước đo Cost / Tokens + tooltip chi tiết. Hai biểu đồ (data-mc-panel) đã
// render sẵn, nút chỉ đổi cái nào hiển thị (kể cả tiêu đề, số tổng năm, chú giải); lựa chọn nhớ trong localStorage vì đổi Year là submit
// lại cả trang. Tooltip là một hộp nổi duy nhất bám theo con trỏ, đọc dữ liệu từ các data-* mà server đã định
// dạng sẵn (tiền tệ / số) nên nội dung an toàn để gán bằng innerHTML.
(function () {
    var chart = document.querySelector('[data-month-chart]');
    if (!chart) { return; }

    var buttons = Array.prototype.slice.call(chart.querySelectorAll('[data-mc-metric]'));
    var metricKey = 'usage.metric';

    function showMetric(name) {
        var target = buttons.filter(function (b) { return b.getAttribute('data-mc-metric') === name; })[0] || buttons[0];
        if (!target) { return; }
        var key = target.getAttribute('data-mc-metric');
        buttons.forEach(function (b) { b.setAttribute('aria-pressed', b === target ? 'true' : 'false'); });
        // Biểu đồ, tiêu đề, số tổng năm và chú giải của từng thước đo đều mang data-mc-panel; phần nào cần
        // giữ chỗ khi ẩn (tiêu đề, số tổng, chú giải) thì usage.css lo, JS chỉ bật/tắt [hidden].
        Array.prototype.forEach.call(chart.querySelectorAll('[data-mc-panel]'), function (panel) {
            panel.hidden = panel.getAttribute('data-mc-panel') !== key;
        });
        try { localStorage.setItem(metricKey, key); } catch (e) { /* bỏ qua */ }
    }

    buttons.forEach(function (b) {
        b.addEventListener('click', function () { showMetric(b.getAttribute('data-mc-metric')); });
    });
    var savedMetric = null;
    try { savedMetric = localStorage.getItem(metricKey); } catch (e) { /* bỏ qua */ }
    if (savedMetric && savedMetric !== 'cost') { showMetric(savedMetric); }

    var cols = Array.prototype.slice.call(chart.querySelectorAll('[data-col]'));
    if (!cols.length) { return; }

    var tip = document.createElement('div');
    tip.className = 'chart-tip';
    tip.setAttribute('role', 'tooltip');
    tip.hidden = true;
    document.body.appendChild(tip);

    function esc(s) {
        return String(s == null ? '' : s)
            .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
    }

    // Bốn phần (chi phí hoặc token, tuỳ thước đo) — cùng thứ tự và màu với đoạn trong cột (từ đáy lên) và với thanh Total Tokens.
    var parts = [
        { key: 'cacheRead', cls: 'seg-cache-read', label: 'Cache read' },
        { key: 'cacheWrite', cls: 'seg-cache-write', label: 'Cache write' },
        { key: 'uncached', cls: 'seg-input', label: 'Uncached input' },
        { key: 'output', cls: 'seg-output', label: 'Output' }
    ];

    function fill(col) {
        var d = col.dataset;
        // Cột Cost một màu (data-plain) ⇒ dòng tách vế không có ô màu, vì biểu đồ không dùng bốn màu đó.
        var plain = d.plain === 'true';
        var rows = parts.map(function (p) {
            return '<div class="chart-tip-row' + (plain ? ' is-plain' : '') + '">' +
                (plain ? '' : '<i class="' + p.cls + '"></i>') +
                '<span>' + p.label + '</span><b>' + esc(d[p.key]) + '</b></div>';
        }).join('');
        tip.innerHTML =
            '<div class="chart-tip-title">' + esc(d.label) + '</div>' +
            rows +
            '<div class="chart-tip-total"><span>' + esc(d.totalLabel) + '</span><b>' + esc(d.total) + '</b></div>' +
            '<div class="chart-tip-note">' + esc(d.note) + '</div>';
    }

    function place(e) {
        var pad = 14;
        var w = tip.offsetWidth;
        var h = tip.offsetHeight;
        var x = e.clientX + pad;
        var y = e.clientY + pad;
        if (x + w > window.innerWidth - 8) { x = e.clientX - w - pad; }
        if (y + h > window.innerHeight - 8) { y = e.clientY - h - pad; }
        tip.style.left = Math.max(8, x) + 'px';
        tip.style.top = Math.max(8, y) + 'px';
    }

    cols.forEach(function (col) {
        col.addEventListener('mouseenter', function () { fill(col); tip.hidden = false; });
        col.addEventListener('mousemove', place);
        col.addEventListener('mouseleave', function () { tip.hidden = true; });
    });
})();

// Tab By Model / By Department / By Project. Cả ba bảng đã render sẵn từ server; tab chỉ đổi panel nào hiển
// thị. Tab đang chọn được nhớ trong localStorage của người xem vì đổi Year là submit lại cả trang — mất bộ
// nhớ (private mode, chặn storage) thì đơn giản quay về tab đầu.
(function () {
    var root = document.querySelector('[data-usage-tabs]');
    if (!root) { return; }

    var tabs = Array.prototype.slice.call(root.querySelectorAll('[data-usage-tab]'));
    var storageKey = 'usage.tab';

    function panelOf(tab) {
        return root.querySelector('[data-usage-panel="' + tab.getAttribute('data-usage-tab') + '"]');
    }

    function select(name, focus) {
        var target = tabs.filter(function (t) { return t.getAttribute('data-usage-tab') === name; })[0] || tabs[0];
        tabs.forEach(function (t) {
            var on = t === target;
            t.classList.toggle('active', on);
            t.setAttribute('aria-selected', on ? 'true' : 'false');
            t.tabIndex = on ? 0 : -1;
            panelOf(t).hidden = !on;
        });
        if (focus) { target.focus(); }
        // Không cần BoschPager.refresh: pager không phụ thuộc panel ẩn/hiện, và giữ nguyên trang đang xem
        // khi quay lại tab là điều người dùng mong đợi.
        try { localStorage.setItem(storageKey, target.getAttribute('data-usage-tab')); } catch (e) { /* bỏ qua */ }
    }

    tabs.forEach(function (tab, i) {
        tab.addEventListener('click', function () { select(tab.getAttribute('data-usage-tab')); });
        // Mũi tên trái/phải, Home/End chuyển tab — mẫu tablist chuẩn của WAI-ARIA.
        tab.addEventListener('keydown', function (e) {
            var next = null;
            if (e.key === 'ArrowRight') { next = tabs[(i + 1) % tabs.length]; }
            else if (e.key === 'ArrowLeft') { next = tabs[(i - 1 + tabs.length) % tabs.length]; }
            else if (e.key === 'Home') { next = tabs[0]; }
            else if (e.key === 'End') { next = tabs[tabs.length - 1]; }
            if (next) { e.preventDefault(); select(next.getAttribute('data-usage-tab'), true); }
        });
    });

    var saved = null;
    try { saved = localStorage.getItem(storageKey); } catch (e) { /* bỏ qua */ }
    if (saved && saved !== 'model') { select(saved); }
})();

// Bảng cây tab By Department (Department → Org Unit → Project). Mọi dòng đã render sẵn, dòng con mang
// [hidden] và data-tree-parent trỏ về id dòng cha. Mở một dòng chỉ hiện con TRỰC TIẾP; đóng thì ẩn cả nhánh
// và đóng luôn các dòng con đang mở, để lần mở sau không bật ra cả cây cũ. [hidden] độc lập với style.display
// mà bộ phân trang (site.js) dùng, nên hai bên không giẫm lên nhau.
(function () {
    var table = document.querySelector('[data-usage-tree] table');
    if (!table) { return; }

    function childrenOf(row) {
        return Array.prototype.slice.call(
            table.querySelectorAll('tr[data-tree-parent="' + row.getAttribute('data-tree-id') + '"]'));
    }

    function setExpanded(row, on) {
        var toggle = row.querySelector('[data-tree-toggle]');
        if (!toggle) { return; }
        var name = toggle.getAttribute('aria-label').replace(/^(Expand|Collapse) /, '');
        toggle.setAttribute('aria-expanded', on ? 'true' : 'false');
        toggle.setAttribute('aria-label', (on ? 'Collapse ' : 'Expand ') + name);
        row.classList.toggle('is-expanded', on);
    }

    function collapse(row) {
        setExpanded(row, false);
        childrenOf(row).forEach(function (child) {
            child.hidden = true;
            collapse(child);
        });
    }

    function expand(row) {
        setExpanded(row, true);
        childrenOf(row).forEach(function (child) { child.hidden = false; });
    }

    table.addEventListener('click', function (e) {
        var toggle = e.target.closest('[data-tree-toggle]');
        if (!toggle) { return; }
        var row = toggle.closest('tr');
        if (toggle.getAttribute('aria-expanded') === 'true') { collapse(row); } else { expand(row); }
    });
})();
