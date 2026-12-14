      // ---- List + detail: rows of a .split-list table carrying data-id are selectable ----
      // Clicking a row marks it .is-selected (one per table) and fires a bubbling 'poc:select' event
      // { id, row } that the page script renders the .split-detail panel from; below 992px, where the panel
      // stacks under the list, it also scrolls the panel into view. A click on a form control inside the row
      // (bulk-select checkbox) is not a selection. pocSelect(target, id) selects from code — the first row on
      // load, the saved row after an edit — and returns false when no row carries that id.
      function splitSelect(row, scroll) {
        var table = row.closest('table');
        if (!table) return;
        table.querySelectorAll('tr.is-selected').forEach(function (r) { r.classList.remove('is-selected'); r.removeAttribute('aria-selected'); });
        row.classList.add('is-selected');
        row.setAttribute('aria-selected', 'true');
        row.dispatchEvent(new CustomEvent('poc:select', { bubbles: true, detail: { id: row.getAttribute('data-id'), row: row } }));
        var split = row.closest('.split'), panel = split && split.querySelector('.split-detail');
        if (scroll && panel && window.matchMedia('(max-width: 991.98px)').matches) panel.scrollIntoView({ block: 'start', behavior: 'smooth' });
      }
      document.addEventListener('click', function (e) {
        var row = e.target.closest && e.target.closest('.split-list tr[data-id]');
        if (!row || !row.isConnected || e.target.closest('input, select, textarea, label')) return;
        splitSelect(row, true);
      });
      window.pocSelect = function (target, id) {
        var host = pocEl(target);
        if (!host) return false;
        var row = Array.prototype.find.call(host.querySelectorAll('tr[data-id]'), function (r) { return r.getAttribute('data-id') === String(id); });
        if (!row) return false;
        splitSelect(row, false);
        return true;
      };

