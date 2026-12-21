      // ---- Data tables: search, filters, sort, pages, result count, filter chips ----
      // A <table data-page-size="N"> (the spec renderer writes one on every list table) behaves like the data
      // table of a production app, whoever draws its rows (the renderer, the POC runtime, the CRUD engine, a
      // page script):
      //   search  <input data-poc-search="#tableId">  → rows whose text holds the query;
      //   filter  <select data-poc-filter="#tableId" data-field="key"> → rows whose value of that field is the
      //           option (the record's value when the POC runtime holds the record, else the column's text);
      //   sort    <th data-field="key" aria-sort="none"><button type="button" class="th-sort" data-sort>…</button>
      //           → a click sorts ascending, again descending; numbers and dates compare as such;
      //   pages   N rows a page, with the footer <div class="table-foot" data-pager-for="#tableId"> holding
      //           .table-count ("Showing 1–10 of 24 leave requests") and an empty <ul class="pagination">;
      //   chips   <div class="filter-chips" data-chips-for="#tableId"> → one removable chip per active
      //           filter or search; <button data-poc-clear="#tableId"> clears them all (shown only then);
      //   empty   a "No matching …" row when the filters hide every row.
      // A filter or search change goes back to page 1. Hidden rows carry `hidden` plus data-filtered-out or
      // data-paged-out, so a test or the UAT driver can tell "filtered away" from "on another page".
      // window.pocTable: refresh(table) re-applies everything (the runtime calls it after each change);
      // reveal(row) turns to the page that holds the row and returns true when it is visible.
      // A table without data-page-size and without bound controls is left alone.
      function ptEl(t) { return typeof t === 'string' ? document.querySelector(t) : t; }
      function ptAll(root, sel) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); }
      function ptSame(a, b) { return String(a == null ? '' : a).trim().toLowerCase() === String(b == null ? '' : b).trim().toLowerCase(); }
      function ptEsc(v) { var d = document.createElement('div'); d.textContent = v == null ? '' : String(v); return d.innerHTML; }
      function ptBound(table, attr) {
        return ptAll(document, '[' + attr + ']').filter(function (c) {
          try { return document.querySelector(c.getAttribute(attr)) === table; } catch (err) { return false; }
        });
      }
      function ptRows(table) { return table.tBodies[0] ? ptAll(table.tBodies[0], ':scope > tr[data-id]') : []; }
      function ptState(table) {
        if (!table.__pocTable) table.__pocTable = { page: 1, key: '', dir: '' };
        return table.__pocTable;
      }
      function ptSize(table) {
        var n = parseInt(table.getAttribute('data-page-size'), 10);
        return n > 0 ? n : 0;
      }
      function ptEntity(table) { return table.getAttribute('data-poc-entity') || table.getAttribute('data-crud-table') || ''; }
      function ptNoun(table, n) {
        var e = ptEntity(table), meta = e && window.pocStore ? window.pocStore.meta(e) : null;
        var one = meta && meta.name ? meta.name : table.getAttribute('data-poc-object') || 'record';
        var many = meta && meta.plural ? meta.plural : one + 's';
        return (n === 1 ? one : many).toLowerCase();
      }
      function ptColumn(table, key) {
        var heads = ptAll(table, 'thead th');
        for (var i = 0; i < heads.length; i++) if (heads[i].getAttribute('data-field') === key) return i;
        return -1;
      }
      function ptRecord(table, tr) {
        var e = ptEntity(table);
        return e && window.pocStore ? window.pocStore.get(e, tr.getAttribute('data-id')) : null;
      }
      function ptRawOf(v) { return v == null ? '' : Array.isArray(v) ? v.join(', ') : String(v); }
      // The value a filter / sort reads: the record's own value when the runtime holds the record (a money
      // cell shows "1,200 USD" but sorts on 1200), else the text of the column's cell.
      function ptValue(table, tr, key) {
        var rec = ptRecord(table, tr);
        if (rec && key in rec) return ptRawOf(rec[key]);
        var i = ptColumn(table, key), cell = i >= 0 ? tr.cells[i] : null;
        if (!cell) return '';
        var main = cell.querySelector('.cell-main');
        return (main || cell).textContent.trim();
      }
      function ptType(table, key) {
        var e = ptEntity(table), meta = e && window.pocStore ? window.pocStore.meta(e) : null;
        var f = meta && meta.fields ? meta.fields.filter(function (x) { return x.key === key; })[0] : null;
        return f ? f.type : '';
      }
      function ptCompare(a, b, type) {
        if (a === b) return 0;
        if (a === '') return 1;                                   // empty values last, whichever the direction
        if (b === '') return -1;
        var na = parseFloat(String(a).replace(/[^\d.\-]/g, '')), nb = parseFloat(String(b).replace(/[^\d.\-]/g, ''));
        if ((type === 'number' || type === 'money' || (!type && /^-?[\d,.]+(\s|$)/.test(a) && /^-?[\d,.]+(\s|$)/.test(b))) && !isNaN(na) && !isNaN(nb))
          return na - nb;
        if (type === 'date' || type === 'datetime' || (!type && /^\d{4}-\d{2}-\d{2}/.test(a) && /^\d{4}-\d{2}-\d{2}/.test(b))) {
          var da = Date.parse(a), db = Date.parse(b);
          if (!isNaN(da) && !isNaN(db)) return da - db;
        }
        return String(a).localeCompare(String(b), undefined, { numeric: true, sensitivity: 'base' });
      }
      function ptQuery(table) {
        return ptBound(table, 'data-poc-search').map(function (s) { return s.value.trim().toLowerCase(); }).join(' ').trim();
      }
      function ptFilters(table) { return ptBound(table, 'data-poc-filter').filter(function (s) { return s.value; }); }
      function ptMatches(table, tr, q, filters) {
        if (q && tr.textContent.toLowerCase().indexOf(q) < 0) return false;
        return filters.every(function (s) { return ptSame(ptValue(table, tr, s.getAttribute('data-field')), s.value); });
      }
      function ptSort(table) {
        var st = ptState(table), tbody = table.tBodies[0];
        ptAll(table, 'thead th[aria-sort]').forEach(function (th) {
          var on = st.key && th.getAttribute('data-field') === st.key;
          th.setAttribute('aria-sort', on ? (st.dir === 'desc' ? 'descending' : 'ascending') : 'none');
        });
        if (!st.key || !tbody) return;
        var type = ptType(table, st.key), sign = st.dir === 'desc' ? -1 : 1;
        var rows = ptRows(table).map(function (tr, i) { return { tr: tr, v: ptValue(table, tr, st.key), i: i }; });
        rows.sort(function (x, y) {
          var c = ptCompare(x.v, y.v, type);
          if (x.v === '' || y.v === '') return c || x.i - y.i;   // empty stays last in both directions
          return c * sign || x.i - y.i;
        });
        var tail = tbody.querySelector(':scope > tr:not([data-id])');
        rows.forEach(function (r) { tbody.insertBefore(r.tr, tail); });
      }
      function ptCountText(table, total, shown, from, to, pages) {
        if (!total) return 'No ' + ptNoun(table) + ' to show';
        if (!shown) return 'No ' + ptNoun(table) + ' match the filters';
        if (pages > 1) return 'Showing ' + from + '–' + to + ' of ' + shown + ' ' + ptNoun(table, shown) + (shown < total ? ' (filtered from ' + total + ')' : '');
        return shown === total ? shown + ' ' + ptNoun(table, shown) : shown + ' of ' + total + ' ' + ptNoun(table, total);
      }
      function ptPager(table, total, shown, from, to, pages) {
        var st = ptState(table);
        ptBound(table, 'data-pager-for').forEach(function (foot) {
          var count = foot.querySelector('.table-count'), list = foot.querySelector('.pagination');
          if (count) count.textContent = ptCountText(table, total, shown, from, to, pages);
          if (!list) return;
          var nav = list.closest('nav') || list;
          nav.hidden = pages < 2;
          if (pages < 2) { list.innerHTML = ''; return; }
          var item = function (label, page, opts) {
            opts = opts || {};
            return '<li class="page-item' + (opts.disabled ? ' disabled' : '') + (opts.active ? ' active' : '') + '">'
              + (opts.gap ? '<span class="page-link">…</span>'
                : '<button type="button" class="page-link" data-page="' + page + '"' + (opts.active ? ' aria-current="page"' : '')
                  + (opts.disabled ? ' disabled' : '') + (opts.aria ? ' aria-label="' + opts.aria + '"' : '') + '>' + label + '</button>')
              + '</li>';
          };
          var html = item('<i class="bi bi-chevron-left" aria-hidden="true"></i>', st.page - 1, { disabled: st.page === 1, aria: 'Previous page' });
          var last = 0;
          for (var p = 1; p <= pages; p++) {
            if (p === 1 || p === pages || Math.abs(p - st.page) <= 1) {
              if (last && p - last > 1) html += item('', 0, { gap: true });
              html += item(String(p), p, { active: p === st.page, aria: 'Page ' + p });
              last = p;
            }
          }
          html += item('<i class="bi bi-chevron-right" aria-hidden="true"></i>', st.page + 1, { disabled: st.page === pages, aria: 'Next page' });
          list.innerHTML = html;
        });
      }
      function ptChips(table, q, filters) {
        ptBound(table, 'data-chips-for').forEach(function (box) {
          var html = filters.map(function (s) {
            var label = s.getAttribute('aria-label') || s.getAttribute('data-field');
            return '<span class="filter-chip">' + ptEsc(label) + ': ' + ptEsc(s.value) + '<button type="button" data-chip-filter="'
              + ptEsc(s.getAttribute('data-field')) + '" data-no-toast aria-label="Remove filter ' + ptEsc(label) + '"><i class="bi bi-x" aria-hidden="true"></i></button></span>';
          }).join('');
          if (q) html += '<span class="filter-chip">“' + ptEsc(q) + '”<button type="button" data-chip-search data-no-toast aria-label="Clear search"><i class="bi bi-x" aria-hidden="true"></i></button></span>';
          box.innerHTML = html;
          box.hidden = !html;
        });
        ptBound(table, 'data-poc-clear').forEach(function (b) { b.hidden = !q && !filters.length; });
      }
      function ptNoResults(table, total, shown) {
        var tbody = table.tBodies[0], none = tbody && tbody.querySelector(':scope > tr.poc-noresults');
        if (!tbody) return;
        if (total && !shown) {
          if (!none) {
            none = document.createElement('tr');
            none.className = 'poc-noresults';
            none.innerHTML = '<td colspan="' + ptAll(table, 'thead th').length + '"><div class="empty-state"><i class="bi bi-search" aria-hidden="true"></i><h3>No matching '
              + ptEsc(ptNoun(table)) + '</h3><p>Try another search or clear the filters.</p>'
              + '<button type="button" class="btn btn-outline-secondary btn-sm" data-poc-clear="#' + ptEsc(table.id) + '" data-no-toast>Clear filters</button></div></td>';
            tbody.appendChild(none);
          }
        } else if (none) none.remove();
      }
      function ptRefresh(t) {
        var table = ptEl(t);
        if (!table || table.tagName !== 'TABLE' || !table.tBodies[0]) return;
        var st = ptState(table), q = ptQuery(table), filters = ptFilters(table), size = ptSize(table);
        ptSort(table);
        var rows = ptRows(table), matching = rows.filter(function (tr) { return ptMatches(table, tr, q, filters); });
        var pages = size ? Math.max(1, Math.ceil(matching.length / size)) : 1;
        if (st.page > pages) st.page = pages;
        if (st.page < 1) st.page = 1;
        var start = size ? (st.page - 1) * size : 0, end = size ? start + size : matching.length;
        rows.forEach(function (tr) {
          var i = matching.indexOf(tr), filtered = i < 0, paged = !filtered && (i < start || i >= end);
          tr.hidden = filtered || paged;
          if (filtered) tr.setAttribute('data-filtered-out', ''); else tr.removeAttribute('data-filtered-out');
          if (paged) tr.setAttribute('data-paged-out', ''); else tr.removeAttribute('data-paged-out');
        });
        ptNoResults(table, rows.length, matching.length);
        ptChips(table, q, filters);
        ptPager(table, rows.length, matching.length, matching.length ? start + 1 : 0, Math.min(end, matching.length), pages);
        if (table.hasAttribute('data-bulk')) bulkSync(table);
        ptHighlights(table, rows);
      }
      // Threshold colouring (table block "highlights" — PocTableBlock.ToneOf decides the same at render time):
      // data-highlights='[{ "field": "<data-field>", "below"?: n, "above"?: n, "tone": "good|warn|bad" }]', first
      // matching rule wins. Re-applied after every refresh, so a number just typed recolours at once.
      function ptHighlights(table, rows) {
        var raw = table.getAttribute('data-highlights');
        if (!raw) return;
        var rules;
        try { rules = JSON.parse(raw); } catch (err) { return; }
        var heads = Array.prototype.slice.call(table.tHead ? table.tHead.rows[0].cells : []);
        rows.forEach(function (tr) {
          heads.forEach(function (th, i) {
            var key = th.getAttribute('data-field'), td = tr.cells[i];
            if (!key || !td) return;
            td.classList.remove('cell-tone-good', 'cell-tone-warn', 'cell-tone-bad');
            var mine = rules.filter(function (r) { return r.field === key; });
            if (!mine.length) return;
            var text = (td.textContent || '').replace(/[^0-9.\-]/g, '');
            if (!text || isNaN(+text)) return;
            var v = +text;
            for (var k = 0; k < mine.length; k++) {
              var r = mine[k];
              if ((r.below == null || v < r.below) && (r.above == null || v >= r.above)) { td.classList.add('cell-tone-' + r.tone); break; }
            }
          });
        });
      }
      function ptReveal(row) {
        var tr = row && row.closest ? row.closest('tr[data-id]') : null, table = tr && tr.closest('table');
        if (!table) return false;
        if (tr.hasAttribute('data-filtered-out')) {                     // filtered away: clear the filters first
          ptClear(table);
        }
        if (tr.hasAttribute('data-paged-out')) {
          var size = ptSize(table), q = ptQuery(table), filters = ptFilters(table);
          var matching = ptRows(table).filter(function (r) { return ptMatches(table, r, q, filters); });
          var i = matching.indexOf(tr);
          if (size && i >= 0) { ptState(table).page = Math.floor(i / size) + 1; ptRefresh(table); }
        }
        return !tr.hidden;
      }
      function ptClear(table) {
        ptBound(table, 'data-poc-search').forEach(function (s) { s.value = ''; });
        ptBound(table, 'data-poc-filter').forEach(function (s) { s.value = ''; });
        ptState(table).page = 1;
        ptRefresh(table);
      }
      function ptManaged(table) {
        return !!table && table.tagName === 'TABLE'
          && (table.hasAttribute('data-page-size') || ptBound(table, 'data-poc-search').length > 0 || ptBound(table, 'data-poc-filter').length > 0);
      }
      function ptTargetOf(control, attr) {
        var t = null;
        try { t = document.querySelector(control.getAttribute(attr)); } catch (err) { t = null; }
        return t && t.tagName === 'TABLE' ? t : null;
      }
      document.addEventListener('input', function (ev) {
        var box = ev.target.closest && ev.target.closest('[data-poc-search]');
        var table = box && ptTargetOf(box, 'data-poc-search');
        if (!table) return;
        ptState(table).page = 1;
        ptRefresh(table);
      });
      document.addEventListener('change', function (ev) {
        var sel = ev.target.closest && ev.target.closest('[data-poc-filter]');
        var table = sel && ptTargetOf(sel, 'data-poc-filter');
        if (!table) return;
        ptState(table).page = 1;
        ptRefresh(table);
      });
      document.addEventListener('click', function (ev) {
        var t = ev.target;
        if (!t.closest) return;
        var sort = t.closest('th [data-sort]');
        if (sort) {
          var th = sort.closest('th'), table = th.closest('table'), st = ptState(table), key = th.getAttribute('data-field');
          st.dir = st.key === key && st.dir === 'asc' ? 'desc' : 'asc';
          st.key = key;
          ptRefresh(table);
          return;
        }
        var page = t.closest('.table-foot [data-page]');
        if (page) {
          var foot = page.closest('.table-foot'), tbl = ptEl(foot.getAttribute('data-pager-for')), n = parseInt(page.getAttribute('data-page'), 10);
          if (tbl && n > 0) { ptState(tbl).page = n; ptRefresh(tbl); }
          return;
        }
        var clear = t.closest('[data-poc-clear]');
        if (clear) { var ct = ptTargetOf(clear, 'data-poc-clear'); if (ct) ptClear(ct); return; }
        var chip = t.closest('[data-chips-for] [data-chip-filter], [data-chips-for] [data-chip-search]');
        if (chip) {
          var box = chip.closest('[data-chips-for]'), table2 = ptEl(box.getAttribute('data-chips-for'));
          if (!table2) return;
          if (chip.hasAttribute('data-chip-search')) ptBound(table2, 'data-poc-search').forEach(function (s) { s.value = ''; });
          else ptBound(table2, 'data-poc-filter').forEach(function (s) { if (s.getAttribute('data-field') === chip.getAttribute('data-chip-filter')) s.value = ''; });
          ptState(table2).page = 1;
          ptRefresh(table2);
        }
      });
      var pocTable = { refresh: ptRefresh, reveal: ptReveal, clear: function (t) { var table = ptEl(t); if (table) ptClear(table); } };
      window.pocTable = pocTable;
      window.pocReveal = ptReveal;
      ptAll(document, 'table').filter(ptManaged).forEach(ptRefresh);
