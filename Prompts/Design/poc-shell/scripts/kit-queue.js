      // ---- Queue helpers: waiting age, bulk selection, menu counters ----
      // pocDaysAgo(n) → 'YYYY-MM-DD' n days before today: seed the "waiting since" dates of a queue with it so
      // the demo shows sensible ages whatever day it is opened. pocAge(date, { warn: 2, overdue: 5 }) → the HTML
      // of an .age-chip ("Today", "1 day", "4 days"), .is-warn from `warn` days and .is-bad from `overdue` days —
      // pass the SLA of the spec. Both read today from the browser clock.
      function pocDaysAgo(n) {
        var d = new Date();
        d.setDate(d.getDate() - (n || 0));
        return calKey(d);
      }
      function pocAge(date, opts) {
        opts = opts || {};
        var m = /^(\d{4})-(\d{2})-(\d{2})/.exec(date || '');
        if (!m) return '';
        var since = new Date(+m[1], +m[2] - 1, +m[3]), now = new Date();
        now.setHours(0, 0, 0, 0);
        var days = Math.max(0, Math.round((now - since) / 86400000));
        var warn = opts.warn == null ? 2 : opts.warn, overdue = opts.overdue == null ? 5 : opts.overdue;
        var tone = days >= overdue ? ' is-bad' : days >= warn ? ' is-warn' : '';
        var text = days === 0 ? 'Today' : days === 1 ? '1 day' : days + ' days';
        return '<span class="age-chip' + tone + '" title="Waiting since ' + m[0] + '"><i class="bi bi-clock"></i>' + text + '</span>';
      }
      window.pocDaysAgo = pocDaysAgo;
      window.pocAge = pocAge;

      // Bulk selection. A <table data-bulk> whose header has <input type="checkbox" data-bulk-all> and whose
      // rows (tr[data-id]) have <input type="checkbox" data-bulk-row> drives the bar
      // <div class="bulk-bar" data-bulk-for="#tableId" hidden><span class="bulk-count"></span>…actions…</div>:
      // the shell keeps "select all" checked / indeterminate, shows the bar with "n selected" while rows are
      // picked, and hides it again when the page script re-renders the rows. pocBulk.selected(t) → the ids;
      // pocBulk.clear(t). A <button data-bulk-clear> inside the bar clears the selection.
      var bulkObserved = [];
      function bulkRows(table) { return Array.prototype.slice.call(table.querySelectorAll('tbody input[data-bulk-row]')); }
      // Rows a filter or another page hides are not part of "select all" (they are not on screen).
      function bulkShown(table) { return bulkRows(table).filter(function (x) { var tr = x.closest('tr'); return !tr || !tr.hidden; }); }
      function bulkSync(table) {
        var rows = bulkRows(table), on = rows.filter(function (x) { return x.checked; });
        var shown = bulkShown(table), shownOn = shown.filter(function (x) { return x.checked; });
        var all = table.querySelector('input[data-bulk-all]');
        if (all) { all.checked = shown.length > 0 && shownOn.length === shown.length; all.indeterminate = shownOn.length > 0 && shownOn.length < shown.length; }
        rows.forEach(function (x) { var tr = x.closest('tr'); if (tr) tr.classList.toggle('is-checked', x.checked); });
        document.querySelectorAll('.bulk-bar[data-bulk-for]').forEach(function (bar) {
          if (document.querySelector(bar.getAttribute('data-bulk-for')) !== table) return;
          bar.hidden = on.length === 0;
          var c = bar.querySelector('.bulk-count');
          if (c) c.textContent = on.length + ' selected';
        });
      }
      function bulkWatch(table) {
        if (bulkObserved.indexOf(table) >= 0 || !window.MutationObserver) return;
        bulkObserved.push(table);
        new MutationObserver(function () { bulkSync(table); }).observe(table, { childList: true, subtree: true });
      }
      document.addEventListener('change', function (e) {
        var box = e.target;
        if (!box.matches || !box.matches('table[data-bulk] input[data-bulk-all], table[data-bulk] input[data-bulk-row]')) return;
        var table = box.closest('table[data-bulk]');
        if (box.hasAttribute('data-bulk-all')) bulkShown(table).forEach(function (x) { x.checked = box.checked; });
        bulkWatch(table);
        bulkSync(table);
      });
      document.addEventListener('click', function (e) {
        var clear = e.target.closest && e.target.closest('.bulk-bar [data-bulk-clear]');
        if (clear) pocBulk.clear(clear.closest('.bulk-bar').getAttribute('data-bulk-for'));
      });
      var pocBulk = {
        selected: function (target) {
          var table = pocEl(target);
          return table ? bulkRows(table).filter(function (x) { return x.checked; })
            .map(function (x) { var tr = x.closest('tr'); return tr ? tr.getAttribute('data-id') : null; })
            .filter(function (id) { return id != null; }) : [];
        },
        clear: function (target) {
          var table = pocEl(target);
          if (!table) return;
          bulkRows(table).forEach(function (x) { x.checked = false; });
          bulkSync(table);
        }
      };
      window.pocBulk = pocBulk;
      document.querySelectorAll('table[data-bulk]').forEach(function (t) { bulkWatch(t); bulkSync(t); });

      // pocNavBadge(label, count) puts the number of items waiting on the menu item that opens `label` (0 or
      // nothing removes it); a closed group header shows the sum of its children so the count is not hidden
      // by a collapsed menu. The badge sits outside .nav-label, so every label lookup (routing, UAT drive,
      // menu-click check) still reads the bare screen name.
      function navBadgeSet(item, n) {
        var b = item.querySelector(':scope > .nav-badge');
        if (!n) { if (b) b.remove(); return; }
        if (!b) {
          b = document.createElement('span');
          b.className = 'nav-badge';
          var chevron = item.querySelector(':scope > .nav-chevron');
          if (chevron) item.insertBefore(b, chevron); else item.appendChild(b);
        }
        b.textContent = n > 99 ? '99+' : String(n);
      }
      window.pocNavBadge = function (label, count) {
        var key = viewKey(label), hit = false;
        document.querySelectorAll('.sidebar-nav .nav-item').forEach(function (item) {
          if (isNavGroupHead(item) || viewKey(navLabel(item)) !== key) return;
          item.__pocBadge = count > 0 ? count : 0;
          navBadgeSet(item, item.__pocBadge);
          hit = true;
        });
        document.querySelectorAll('.sidebar-nav .nav-group').forEach(function (group) {
          var head = group.querySelector(':scope > .nav-item'), sum = 0;
          group.querySelectorAll('.nav-sub .nav-item').forEach(function (item) { sum += item.__pocBadge || 0; });
          if (head) navBadgeSet(head, sum);
        });
        return hit;
      };
      document.querySelectorAll('[data-calendar]').forEach(function (h) {
        try { pocCalendar(h, JSON.parse(h.getAttribute('data-calendar'))); }
        catch (err) { console.warn('pocCalendar: invalid data-calendar JSON', err); }
      });

