/* Command bar — hành vi client-side dùng chung cho mẫu Bosch (_CommandBar.cshtml).
 *
 * Mỗi <div class="command-bar" data-cbar> có thể trỏ tới một bảng/danh sách qua
 * data-cbar-target (CSS selector). Ô [data-cbar-search] lọc hàng của phần tử đó theo văn bản.
 *
 * Hàng dữ liệu = <tbody> <tr> với bảng (bỏ qua tr có data-cbar-skip), hoặc phần tử
 * con trực tiếp với danh sách. Không đụng tới bộ lọc server: tìm kiếm chỉ tác động
 * lên các hàng đang render ở client.
 */
(function () {
    'use strict';

    function rowsOf(target) {
        if (!target) return [];
        if (target.tagName === 'TABLE') {
            var tbody = target.tBodies && target.tBodies[0] ? target.tBodies[0] : target;
            return Array.prototype.filter.call(
                tbody.querySelectorAll(':scope > tr'),
                function (tr) { return !tr.hasAttribute('data-cbar-skip') && !tr.classList.contains('cbar-empty-row'); });
        }
        // Danh sách (không phải bảng): mỗi phần tử con là một mục (dùng cho tìm kiếm).
        return Array.prototype.filter.call(target.children, function (el) {
            return !el.classList.contains('cbar-empty-row') && !el.hasAttribute('data-cbar-skip');
        });
    }

    function ensureEmptyRow(target) {
        var existing = target.querySelector('.cbar-empty-row');
        if (existing) return existing;
        var node;
        if (target.tagName === 'TABLE') {
            var tbody = target.tBodies && target.tBodies[0] ? target.tBodies[0] : target;
            var cols = 1;
            var headRow = target.tHead ? target.tHead.rows[0] : null;
            if (headRow) cols = headRow.cells.length;
            node = document.createElement('tr');
            node.className = 'cbar-empty-row';
            var td = document.createElement('td');
            td.colSpan = cols;
            td.style.textAlign = 'center';
            td.style.color = 'var(--muted)';
            td.style.padding = '24px';
            td.textContent = 'No results found.';
            node.appendChild(td);
            tbody.appendChild(node);
        } else {
            node = document.createElement('div');
            node.className = 'cbar-empty-row';
            node.style.textAlign = 'center';
            node.style.color = 'var(--muted)';
            node.style.padding = '24px';
            node.textContent = 'No results found.';
            target.appendChild(node);
        }
        return node;
    }

    function initBar(bar) {
        var selector = bar.getAttribute('data-cbar-target');
        var target = selector ? document.querySelector(selector) : null;

        function applyFilter(term) {
            if (!target) return;
            term = (term || '').trim().toLowerCase();
            var rows = rowsOf(target);
            var visible = 0;
            rows.forEach(function (row) {
                var match = !term || (row.textContent || '').toLowerCase().indexOf(term) !== -1;
                row.style.display = match ? '' : 'none';
                // Đánh dấu để bộ phân trang (BoschPager) biết hàng nào bị lọc bỏ.
                row.classList.toggle('cbar-filtered', !match);
                if (match) visible++;
            });

            // Dòng "không có kết quả" chỉ khi đang tìm mà rỗng.
            var empty = target.querySelector('.cbar-empty-row');
            if (term && visible === 0) {
                empty = empty || ensureEmptyRow(target);
                empty.classList.add('show');
            } else if (empty) {
                empty.classList.remove('show');
            }

            // Tính lại trang hiện hành theo các hàng còn qua bộ lọc.
            if (window.BoschPager) { window.BoschPager.refresh(target); }
        }

        // ---- Tìm kiếm ----
        var search = bar.querySelector('[data-cbar-search]');
        if (search && target) {
            search.addEventListener('input', function () { applyFilter(search.value); });
            // Thanh vừa có bộ lọc server (thẻ <form method="get">) vừa có ô tìm kiếm client
            // (vd Audit Log): Enter trong ô này sẽ submit form và nạp lại trang, xoá sạch từ khoá
            // vừa gõ. Tìm kiếm đã lọc ngay theo từng ký tự nên Enter không còn việc gì để làm.
            search.addEventListener('keydown', function (e) {
                if (e.key === 'Enter') e.preventDefault();
            });
        }
    }

    function init() {
        document.querySelectorAll('.command-bar[data-cbar]').forEach(initBar);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
