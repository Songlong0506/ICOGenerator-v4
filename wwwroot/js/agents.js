// Clicking the agent color swatch opens the native color picker and previews the
// chosen color live on both the header swatch and the matching sidebar circle.
(function () {
    const swatch = document.getElementById('agentColorSwatch');
    const input = document.getElementById('agentColorInput');
    if (!swatch || !input) return;

    swatch.addEventListener('click', function () { input.click(); });

    function preview() {
        swatch.style.background = input.value;
        const activeCircle = document.querySelector('.agent-item.active .circle');
        if (activeCircle) activeCircle.style.background = input.value;
    }
    input.addEventListener('input', preview);
    input.addEventListener('change', preview);
})();

(function () {
    const scroll = document.getElementById('toolsScroll');
    if (!scroll) return;

    const searchInput = document.getElementById('toolSearch');
    const selectedCount = document.getElementById('toolsSelectedCount');
    const emptyMsg = document.getElementById('toolsEmpty');
    const groups = Array.from(scroll.querySelectorAll('.tool-group'));
    const checkboxes = Array.from(scroll.querySelectorAll('.tool-checkbox'));
    const selectedBar = document.getElementById('toolsSelected');
    const selectedChips = document.getElementById('toolsSelectedChips');
    const dirtyDot = document.getElementById('toolsDirtyDot');

    let activeFilter = 'all';

    function reflectCard(checkbox) {
        const card = checkbox.closest('.tool-row');
        const badge = card.querySelector('.badge');
        card.dataset.enabled = checkbox.checked ? 'true' : 'false';
        if (checkbox.checked) {
            card.classList.add('enabled');
            badge.classList.remove('gray');
            badge.classList.add('green');
            badge.textContent = 'Enabled';
        } else {
            card.classList.remove('enabled');
            badge.classList.remove('green');
            badge.classList.add('gray');
            badge.textContent = 'Disabled';
        }
    }

    // Rebuild the "selected" summary bar from the currently checked tools.
    function renderSelectedBar() {
        const checked = checkboxes.filter(c => c.checked);
        selectedBar.classList.toggle('is-empty', checked.length === 0);
        selectedChips.innerHTML = '';
        checked
            .map(function (cb) {
                const row = cb.closest('.tool-row');
                return { id: cb.value, name: row.querySelector('.tool-row-name').textContent, key: row.dataset.name || '' };
            })
            .sort(function (a, b) { return a.key.localeCompare(b.key); })
            .forEach(function (item) {
                const chip = document.createElement('button');
                chip.type = 'button';
                chip.className = 'sel-chip';
                chip.dataset.toolId = item.id;
                chip.title = 'Remove ' + item.name;
                const label = document.createElement('span');
                label.textContent = item.name;
                const x = document.createElement('span');
                x.className = 'sel-chip-x';
                x.setAttribute('aria-hidden', 'true');
                x.textContent = '✕';
                chip.appendChild(label);
                chip.appendChild(x);
                selectedChips.appendChild(chip);
            });
    }

    function updateSelectedCount() {
        selectedCount.textContent = checkboxes.filter(c => c.checked).length;
        renderSelectedBar();
        // Chấm "chưa lưu" trên tab Tools: tách tab rồi thì dễ tick tool xong chuyển tab và quên bấm Save.
        if (dirtyDot) dirtyDot.hidden = checkboxes.every(c => c.checked === c.defaultChecked);
    }

    // Sort rows inside every group by name.
    function applySort() {
        groups.forEach(function (group) {
            const body = group.querySelector('.tool-group-body');
            const rows = Array.from(body.querySelectorAll('.tool-row'));
            rows.sort(function (a, b) {
                return (a.dataset.name || '').localeCompare(b.dataset.name || '');
            });
            rows.forEach(function (r) { body.appendChild(r); });
        });
    }

    function matchesFilter(card) {
        if (activeFilter === 'enabled') return card.dataset.enabled === 'true';
        if (activeFilter === 'disabled') return card.dataset.enabled !== 'true';
        return true;
    }

    function applyFilters() {
        const term = searchInput.value.trim().toLowerCase();
        let anyVisible = false;

        groups.forEach(function (group) {
            const cards = Array.from(group.querySelectorAll('.tool-row'));
            let visibleInGroup = 0;
            cards.forEach(function (card) {
                const hit = (!term || card.dataset.search.indexOf(term) !== -1) && matchesFilter(card);
                card.hidden = !hit;
                if (hit) visibleInGroup++;
            });
            group.hidden = visibleInGroup === 0;
            if (visibleInGroup > 0) anyVisible = true;
            syncGroupCheckbox(group);
        });

        emptyMsg.hidden = anyVisible;
    }

    function syncGroupCheckbox(group) {
        const groupCheck = group.querySelector('.group-check');
        const visibleCards = Array.from(group.querySelectorAll('.tool-row')).filter(c => !c.hidden);
        const visibleBoxes = visibleCards.map(c => c.querySelector('.tool-checkbox'));
        const checked = visibleBoxes.filter(b => b.checked).length;

        // group enabled/total counters reflect ALL tools in the group, not just filtered
        const allBoxes = Array.from(group.querySelectorAll('.tool-checkbox'));
        group.querySelector('.grp-enabled').textContent = allBoxes.filter(b => b.checked).length;

        if (visibleBoxes.length === 0) {
            groupCheck.checked = false;
            groupCheck.indeterminate = false;
        } else if (checked === 0) {
            groupCheck.checked = false;
            groupCheck.indeterminate = false;
        } else if (checked === visibleBoxes.length) {
            groupCheck.checked = true;
            groupCheck.indeterminate = false;
        } else {
            groupCheck.checked = false;
            groupCheck.indeterminate = true;
        }
    }

    checkboxes.forEach(function (checkbox) {
        checkbox.addEventListener('change', function () {
            reflectCard(checkbox);
            updateSelectedCount();
            syncGroupCheckbox(checkbox.closest('.tool-group'));
            if (activeFilter !== 'all') applyFilters();
        });
    });

    // Group "select all" (applies to currently visible cards in the group)
    groups.forEach(function (group) {
        const groupCheck = group.querySelector('.group-check');
        groupCheck.addEventListener('change', function () {
            const visibleBoxes = Array.from(group.querySelectorAll('.tool-row'))
                .filter(c => !c.hidden)
                .map(c => c.querySelector('.tool-checkbox'));
            visibleBoxes.forEach(function (b) {
                b.checked = groupCheck.checked;
                reflectCard(b);
            });
            updateSelectedCount();
            if (activeFilter !== 'all') applyFilters(); else syncGroupCheckbox(group);
        });

        const toggle = group.querySelector('.tool-group-toggle');
        toggle.addEventListener('click', function () {
            const collapsed = group.classList.toggle('collapsed');
            toggle.setAttribute('aria-expanded', String(!collapsed));
        });
    });

    let searchTimer;
    searchInput.addEventListener('input', function () {
        clearTimeout(searchTimer);
        searchTimer = setTimeout(applyFilters, 120);
    });

    // Removing a tool from the selected bar unchecks its underlying checkbox.
    if (selectedChips) {
        selectedChips.addEventListener('click', function (e) {
            const chip = e.target.closest('.sel-chip');
            if (!chip) return;
            const box = checkboxes.find(c => c.value === chip.dataset.toolId);
            if (!box || !box.checked) return;
            box.checked = false;
            reflectCard(box);
            updateSelectedCount();
            syncGroupCheckbox(box.closest('.tool-group'));
            if (activeFilter !== 'all') applyFilters();
        });
    }

    groups.forEach(syncGroupCheckbox);
    updateSelectedCount();
    applySort();
})();

// Tab Prompts / Tools trong panel agent. Chỉ ẩn/hiện panel — cả hai vẫn trong cùng form Update nên checkbox
// tool ở tab ẩn vẫn được gửi khi Save. Tab đang mở giữ ở hash URL (#tools); gắn hash vào action của form
// (redirect sau POST không có fragment ⇒ trình duyệt giữ fragment của request) và vào link đổi agent.
(function () {
    const tabs = Array.from(document.querySelectorAll('.agent-tab'));
    const panels = Array.from(document.querySelectorAll('.agent-tab-panel'));
    if (tabs.length === 0) return;

    const form = document.getElementById('agentForm');
    const formAction = form ? form.getAttribute('action').split('#')[0] : null;
    const agentLinks = Array.from(document.querySelectorAll('a.agent-item'));
    const names = tabs.map(t => t.dataset.tab);

    function select(name, focus) {
        if (names.indexOf(name) === -1) name = names[0];
        tabs.forEach(function (t) {
            const on = t.dataset.tab === name;
            t.classList.toggle('active', on);
            t.setAttribute('aria-selected', String(on));
            t.tabIndex = on ? 0 : -1;
            if (on && focus) t.focus();
        });
        panels.forEach(function (p) { p.hidden = p.dataset.panel !== name; });

        // Tab mặc định không cần hash để URL gọn.
        const hash = name === names[0] ? '' : '#' + name;
        history.replaceState(null, '', window.location.pathname + window.location.search + hash);
        if (form) form.setAttribute('action', formAction + hash);
        agentLinks.forEach(function (a) {
            a.setAttribute('href', a.getAttribute('href').split('#')[0] + hash);
        });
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

    select(window.location.hash.replace('#', ''));
})();

// Popup "Checklist học được" của vai đang chọn: nạp thân checklist (partial) mỗi lần mở để luôn thấy bản
// mới nhất. Form bên trong POST bình thường tới SaveChecklist ⇒ redirect về Agents?checklist=true ⇒ popup
// tự mở lại (data-auto-open) và toast báo kết quả.
(function () {
    const trigger = document.getElementById('checklistOpen');
    const modal = document.getElementById('checklistModal');
    const body = document.getElementById('checklistModalBody');
    if (!trigger || !modal || !body) return;

    async function open() {
        modal.classList.remove('hidden');
        body.innerHTML = '<p class="muted">Loading…</p>';
        try {
            const res = await fetch(trigger.dataset.modalUrl, { credentials: 'same-origin' });
            if (!res.ok) throw new Error(res.status);
            body.innerHTML = await res.text();
            if (window.initChecklist) window.initChecklist(body);
        } catch (e) {
            body.innerHTML = '<p class="alert error">Could not load the checklist. Try again or <a href="' + trigger.href + '">open it on its own page</a>.</p>';
        }
    }

    function close() { modal.classList.add('hidden'); }

    trigger.addEventListener('click', function (e) { e.preventDefault(); open(); });
    modal.addEventListener('click', function (e) {
        if (e.target === modal || e.target.closest('[data-checklist-close]')) close();
    });
    document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape' && !modal.classList.contains('hidden')) close();
    });

    if (trigger.dataset.autoOpen === 'true') {
        open();
        // Bỏ ?checklist=true khỏi URL để F5 không tự mở lại popup.
        const url = new URL(window.location.href);
        url.searchParams.delete('checklist');
        history.replaceState(null, '', url);
    }
})();
