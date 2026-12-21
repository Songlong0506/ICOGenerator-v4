      // ---- Live runtime of a POC built from its screen spec (pocStore) ----
      // A POC rendered from poc-screens.json carries its sample records in <template id="pocData">, plus what the
      // shell needs to show a value exactly like the renderer did (field types, money unit, status tones). The
      // runtime keeps those records in ONE in-memory store and makes the standard behaviour of a business app
      // work without page script:
      //   - design actions (buttons with data-poc-action / data-poc-kind): a transition moves the record from
      //     data-from to data-to (a destructive one — Reject, Cancel… — and a delete ask first, with an optional
      //     reason that lands in the history); a view opens the detail screen filled with that record, or a
      //     record dialog when the design has no detail screen; an export downloads the records as CSV;
      //   - workflow forms (form[data-poc-form]): validated with the field rules on the inputs, then the record is
      //     created (key from the existing keys' pattern, first state, today on system dates) or updated (an edit
      //     action opens the form pre-filled); a submit button that is a transition also moves the record;
      //   - wizards without an onFinish create the record; the "Review & Submit" step lists what was entered;
      //   - the search box of library grids, the library's facet tree and chips (tables: the data-table kit, table.js);
      //   - every view of a record follows the store: table rows (cells, badge, data-state, which data-when
      //     buttons show), kanban cards (move to the new column), the detail screen and the list + detail panel
      //     (badge, stepper, fields, history), the calendar, the KPIs (data-poc-metric) and the charts whose spec
      //     has a source — the numbers always agree with the records. The tree, timeline, graph and comparison
      //     views (kit-hierarchy.js, kit-timeline.js, kit-graph.js, kit-compare.js) redraw themselves on
      //     'poc:storechange'.
      // The page script stays in charge wherever it wants to be: a task registered with pocAction(task, fn) is the
      // script's (no default behaviour), a submit listener that calls preventDefault() takes the form over, and
      // pocForm(entity, { validate?(values) → message | { fieldKey: message }, beforeSave?(values, ctx) → values,
      // afterSave?(record, ctx) }) adds business rules to the default save. The store itself:
      //   pocStore.records(entity, filter?) / get(entity, id) / add(entity, values) / update(entity, id, patch) /
      //   remove(entity, id) / transition(entity, id, toState, { note }) / history(entity, id) / meta(entity) /
      //   text(entity, record, fieldKey) — a value as the renderer shows it (number format, money unit, Yes/No) /
      //   on(fn({ entity, id, action, record })) → unsubscribe. Every change also fires 'poc:storechange' (a reload
      //   of the CRUD engine too, with action 'reload' and no id).
      //   pocConfirm({ title, text, confirm, danger, reason }) → Promise<{ ok, reason }> — the app's own dialog.
      //   pocShowRecord(entity, id) — the read-only record dialog.
      // A POC written as HTML has no #pocData: nothing here runs.
      var rtAll = (window.pocData && window.pocData()) || {};
      var rtOn = Object.keys(rtAll).length > 0;
      var rtRecords = {}, rtHistory = {}, rtListeners = [], rtFormHooks = {}, rtSeq = 0;
      Object.keys(rtAll).forEach(function (e) {
        rtRecords[e] = (rtAll[e].records || []).map(rtClone);
        rtHistory[e] = {};
      });

      function rtClone(v) { return v == null ? v : JSON.parse(JSON.stringify(v)); }
      function rtSame(a, b) { return String(a == null ? '' : a).trim().toLowerCase() === String(b == null ? '' : b).trim().toLowerCase(); }
      function rtEsc(v) { var d = document.createElement('div'); d.textContent = v == null ? '' : String(v); return d.innerHTML; }
      function rtMeta(e) { return rtAll[e] || null; }
      function rtFields(e) { var m = rtMeta(e); return m && m.fields ? m.fields : []; }
      function rtField(e, keyOrName) {
        var list = rtFields(e);
        for (var i = 0; i < list.length; i++) if (list[i].key === keyOrName) return list[i];
        for (var j = 0; j < list.length; j++) if (rtSame(list[j].name, keyOrName)) return list[j];
        return null;
      }
      function rtEntityOf(objectName) {
        var keys = Object.keys(rtAll);
        for (var i = 0; i < keys.length; i++) if (keys[i] === objectName || rtSame(rtAll[keys[i]].name, objectName)) return keys[i];
        return null;
      }
      function rtIndex(e, id) {
        var list = rtRecords[e] || [];
        for (var i = 0; i < list.length; i++) if (String(list[i].id) === String(id)) return i;
        return -1;
      }
      function rtRaw(v) {
        if (v == null) return '';
        if (Array.isArray(v)) return v.map(rtRaw).join(', ');
        return String(v);
      }
      function rtNum(v) {
        if (typeof v === 'number') return isFinite(v) ? v : null;
        var s = String(v == null ? '' : v).replace(/,/g, '').trim();
        if (!s || !/^-?\d*\.?\d+$/.test(s)) return null;
        return parseFloat(s);
      }
      function rtFmtNum(n) { return Number(n).toLocaleString('en-US', { maximumFractionDigits: 2 }); }
      function rtState(e, rec) { var m = rtMeta(e); return m && m.status && rec ? rtRaw(rec[m.status]) : ''; }
      // A record's name: its key; with no key, the caption fields joined (pocData "label" — PocSpecModel.Caption),
      // so a detail heading is "ELEMENT-02 · LSX-1007", never the row's hash id.
      function rtKeyText(e, rec) {
        var m = rtMeta(e);
        if (!rec) return '';
        if (m && !m.key && m.label && m.label.length) {
          var caption = m.label.map(function (k) { return rtRaw(rec[k]); }).filter(function (v) { return v; }).join(' · ');
          if (caption) return caption;
        }
        return rtRaw(m && m.key ? rec[m.key] : rec.id) || String(rec.id);
      }
      function rtTone(e, state) {
        var tones = (rtMeta(e) || {}).tones || {};
        for (var k in tones) if (rtSame(k, state)) return tones[k];
        return 'secondary';
      }
      function rtWho() { return window.pocRole ? (window.pocRole() || '') : ''; }
      function rtNow() {
        try { return new Date().toLocaleString('en-GB', { day: '2-digit', month: 'short', hour: '2-digit', minute: '2-digit' }); }
        catch (err) { return new Date().toISOString().slice(0, 16).replace('T', ' '); }
      }
      function rtToday(withTime) {
        var d = new Date(), p = function (n) { return (n < 10 ? '0' : '') + n; };
        var s = d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate());
        return withTime ? s + 'T' + p(d.getHours()) + ':' + p(d.getMinutes()) : s;
      }
      function rtAll$(root, sel) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); }
      function rtById(root, sel, id) {
        return rtAll$(root, sel).filter(function (el) { return el.getAttribute('data-id') === String(id); })[0] || null;
      }
      function rtNoun(e, many) { var m = rtMeta(e) || {}; return (many ? (m.plural || m.name + 's') : (m.name || e)).toLowerCase(); }

      // ---------------------------------------------------------------- values shown like the renderer shows them
      function rtDisplay(f, raw) {
        if (!f || raw === '') return raw;
        if (f.type === 'money' || f.type === 'number') {
          var n = rtNum(raw);
          if (n === null) return raw;
          return rtFmtNum(n) + (f.type === 'money' && f.unit ? ' ' + f.unit : '');
        }
        if (f.type === 'bool') return /^(true|1|yes)$/i.test(raw) ? 'Yes' : 'No';
        if (f.type === 'datetime' && raw.charAt(10) === 'T') return raw.slice(0, 10) + ' ' + raw.slice(11);
        return raw;
      }
      function rtInitials(name) {
        var parts = String(name).trim().split(/\s+/).filter(Boolean);
        if (!parts.length) return '?';
        if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
        return (parts[0].charAt(0) + parts[parts.length - 1].charAt(0)).toUpperCase();
      }
      function rtBadge(e, state) {
        return '<span class="badge text-bg-' + rtTone(e, state) + '">' + rtEsc(state) + '</span>';
      }
      function rtCell(e, key, rec, full) {
        var f = rtField(e, key), raw = rtRaw(rec ? rec[key] : '');
        if (!f || raw === '') return raw === '' ? '<span class="text-muted">–</span>' : rtEsc(raw);
        if ((rtMeta(e) || {}).status === f.key) return rtBadge(e, raw);
        if (f.type === 'user')
          return '<span class="d-inline-flex align-items-center gap-2"><span class="avatar">' + rtEsc(rtInitials(raw)) + '</span>' + rtEsc(raw) + '</span>';
        if (f.type === 'longtext' && !full && raw.length > 80)
          return '<span title="' + rtEsc(raw) + '">' + rtEsc(raw.slice(0, 77).trim()) + '…</span>';
        if (f.type === 'file')
          return '<span class="d-inline-flex align-items-center gap-1"><i class="bi bi-paperclip" aria-hidden="true"></i>' + rtEsc(raw) + '</span>';
        var ref = f.type === 'reference' ? rtRefTitle(f.reference, raw) : '';
        if (ref) return '<span class="ref-cell">' + rtEsc(ref) + '<span class="ref-key">' + rtEsc(raw) + '</span></span>';
        return rtEsc(rtDisplay(f, raw));
      }
      // Name of the record a reference written as its CODE points to (same rule as PocRenderKit.ReferenceTitle):
      // the cell shows the name with the code under it; '' = show the value as it is. Only when the key is a code
      // the system generates — a key people type ("Shift 1 (06:00–14:00)") already reads as a name.
      function rtRefTitle(target, raw) {
        var m = target && rtMeta(target), kf = m && m.key ? rtField(target, m.key) : null;
        if (!m || !kf || !kf.system || !m.title || m.key === m.title) return '';
        var hit = (rtRecords[target] || []).filter(function (r) { return rtSame(rtRaw(r[m.key]), raw); })[0];
        var text = hit ? rtRaw(hit[m.title]) : '';
        return text.trim() && !rtSame(text, raw) ? text : '';
      }

      // ---------------------------------------------------------------- the store
      function rtNextKey(e) {
        var m = rtMeta(e) || {}, list = rtRecords[e] || [], best = null;
        list.forEach(function (r) {
          var hit = /^(.*?)(\d+)$/.exec(rtRaw(m.key ? r[m.key] : r.id));
          if (hit && (!best || +hit[2] > best.n)) best = { prefix: hit[1], n: +hit[2], width: hit[2].length };
        });
        if (best) {
          var num = String(best.n + 1);
          while (num.length < best.width) num = '0' + num;
          return best.prefix + num;
        }
        var initials = String(m.name || e).split(/\s+/).map(function (w) { return w.charAt(0); }).join('').toUpperCase() || 'R';
        return initials + '-' + ('00' + (list.length + 1)).slice(-3);
      }
      function rtLog(e, id, entry) {
        var h = rtHistory[e] || (rtHistory[e] = {});
        (h[id] || (h[id] = [])).unshift(entry);
      }
      function rtEmit(e, id, action, rec) {
        rtSync(e, id, action, rec);
        rtLive();
        var change = { entity: e, id: id, action: action, record: rtClone(rec) };
        rtListeners.slice().forEach(function (fn) {
          try { fn(change); } catch (err) { console.error(err); }
        });
        document.dispatchEvent(new CustomEvent('poc:storechange', { detail: change }));
      }
      var pocStore = {
        entities: function () { return Object.keys(rtRecords); },
        meta: function (e) {
          var m = rtMeta(e);
          if (!m) return null;
          var copy = rtClone(m);
          delete copy.records;
          return copy;
        },
        records: function (e, filter) {
          var list = (rtRecords[e] || []).map(rtClone);
          return typeof filter === 'function' ? list.filter(filter) : list;
        },
        get: function (e, id) { var i = rtIndex(e, id); return i < 0 ? null : rtClone(rtRecords[e][i]); },
        add: function (e, values) {
          if (!rtRecords[e]) return null;
          var m = rtMeta(e) || {}, rec = {};
          for (var k in (values || {})) rec[k] = values[k];
          if (m.key && rtRaw(rec[m.key]) === '') rec[m.key] = rtNextKey(e);
          if (m.status && rtRaw(rec[m.status]) === '' && m.states && m.states.length) rec[m.status] = m.states[0];
          rtFields(e).forEach(function (f) {
            if (!f.system || rtRaw(rec[f.key]) !== '') return;
            if (f.type === 'date') rec[f.key] = rtToday(false);
            else if (f.type === 'datetime') rec[f.key] = rtToday(true);
            else if (f.type === 'user' && rtWho()) rec[f.key] = rtWho();
          });
          var id = rec.id != null && rtRaw(rec.id) !== '' ? String(rec.id) : (m.key ? rtRaw(rec[m.key]) : '') || ('n' + (++rtSeq));
          while (rtIndex(e, id) >= 0) id = id + '-' + (++rtSeq);
          rec.id = id;
          rtRecords[e].unshift(rec);
          rtLog(e, id, { state: rtState(e, rec) || 'Created', note: 'Created', by: rtWho(), at: rtNow() });
          rtEmit(e, id, 'add', rec);
          return rtClone(rec);
        },
        update: function (e, id, patch) {
          var i = rtIndex(e, id);
          if (i < 0) return null;
          var rec = rtRecords[e][i], before = rtState(e, rec);
          for (var k in (patch || {})) if (k !== 'id') rec[k] = patch[k];
          var after = rtState(e, rec);
          if (after && !rtSame(after, before)) rtLog(e, rec.id, { state: after, by: rtWho(), at: rtNow() });
          rtEmit(e, rec.id, 'update', rec);
          return rtClone(rec);
        },
        remove: function (e, id) {
          var i = rtIndex(e, id);
          if (i < 0) return false;
          var rec = rtRecords[e].splice(i, 1)[0];
          rtEmit(e, rec.id, 'remove', rec);
          return true;
        },
        transition: function (e, id, to, opts) {
          var m = rtMeta(e) || {}, i = rtIndex(e, id);
          if (i < 0 || !m.status) return null;
          var rec = rtRecords[e][i];
          rec[m.status] = to;
          rtLog(e, rec.id, { state: to, note: (opts && opts.note) || '', by: rtWho(), at: rtNow() });
          rtEmit(e, rec.id, 'transition', rec);
          return rtClone(rec);
        },
        history: function (e, id) { return rtClone(((rtHistory[e] || {})[id]) || []); },
        text: function (e, rec, key) { return rtDisplay(rtField(e, key), rtRaw(rec ? rec[key] : '')); },
        on: function (fn) {
          if (typeof fn !== 'function') return function () {};
          rtListeners.push(fn);
          return function () { var i = rtListeners.indexOf(fn); if (i >= 0) rtListeners.splice(i, 1); };
        }
      };
      window.pocStore = pocStore;
      window.pocForm = function (e, hooks) { if (e) rtFormHooks[e] = hooks || {}; };

      // ---------------------------------------------------------------- keeping every view in step with the store
      // Buttons tied to a state show only in that state; a "…" menu with no item left for the state hides too.
      function rtApplyWhen(host, state) {
        rtAll$(host, '[data-when]').forEach(function (b) { b.hidden = !rtSame(b.getAttribute('data-when'), state); });
        rtAll$(host, '.dropdown').forEach(function (d) {
          var items = rtAll$(d, '.dropdown-menu [data-poc-action]');
          if (items.length) d.hidden = !items.some(function (b) { return !b.hidden; });
        });
      }
      function rtHeads(table) { return rtAll$(table, 'thead th'); }
      function rtFillRow(table, tr, e, rec) {
        var state = rtState(e, rec), box = tr.querySelector('input[data-bulk-row]'), checked = !!(box && box.checked), html = '';
        tr.setAttribute('data-id', rec.id);
        if (state) tr.setAttribute('data-state', state); else tr.removeAttribute('data-state');
        rtHeads(table).forEach(function (th) {
          if (th.classList.contains('check-col')) {
            html += '<td class="check-col"><input type="checkbox" class="form-check-input" data-bulk-row aria-label="Select ' + rtEsc(rec.id) + '"' + (checked ? ' checked' : '') + '></td>';
          } else if (th.hasAttribute('data-actions')) {
            var tpl = th.querySelector('template[data-poc-row-actions]');
            html += '<td class="text-end text-nowrap">' + (tpl ? tpl.innerHTML : '') + '</td>';
          } else {
            var k = th.getAttribute('data-field'), merge = th.getAttribute('data-merge-title');
            html += '<td' + (th.classList.contains('text-end') ? ' class="text-end"' : '') + '>'
              + (merge ? '<div class="cell-main">' + rtEsc(rtRaw(rec[k])) + '</div><div class="cell-sub">' + rtEsc(rtRaw(rec[merge])) + '</div>' : rtCell(e, k, rec))
              + '</td>';
          }
        });
        tr.innerHTML = html;
        rtApplyWhen(tr, state);
      }
      function rtEmptyRow(table, e) {
        var tbody = table.tBodies[0];
        if (!tbody) return;
        var rows = rtAll$(tbody, 'tr[data-id]');
        rtAll$(tbody, 'tr.poc-empty').forEach(function (r) { if (rows.length) r.remove(); });
        rtAll$(tbody, 'tr:not([data-id])').forEach(function (r) { if (rows.length && r.querySelector('.empty-state')) r.remove(); });
        if (!rows.length && !tbody.querySelector('tr:not([data-id])')) {
          var tr = document.createElement('tr');
          tr.className = 'poc-empty';
          tr.innerHTML = '<td colspan="' + rtHeads(table).length + '"><div class="empty-state"><i class="bi bi-inbox" aria-hidden="true"></i><h3>No '
            + rtEsc(rtNoun(e, true)) + ' yet</h3><p>' + rtEsc((rtMeta(e) || {}).plural || '') + ' you add will show up here.</p></div></td>';
          tbody.appendChild(tr);
        }
      }
      function rtFlash(el) {
        if (!el) return;
        el.classList.remove('is-changed');
        void el.offsetWidth;
        el.classList.add('is-changed');
        setTimeout(function () { el.classList.remove('is-changed'); }, 1600);
      }
      function rtSyncTable(table, e, id, action, rec) {
        var tbody = table.tBodies[0];
        if (!tbody) return;
        var tr = rtById(tbody, 'tr[data-id]', id);
        var isNew = !tr;
        if (action === 'remove') {
          if (tr) tr.remove();
        } else {
          if (isNew) { tr = document.createElement('tr'); tbody.insertBefore(tr, tbody.firstChild); }
          rtFillRow(table, tr, e, rec);
        }
        rtEmptyRow(table, e);
        ptRefresh(table);                                       // sort, filters and pages of the data-table kit
        // A new record shows where it landed (its page), unless the user's own filters hide it.
        if (tr && action !== 'remove') { if (isNew && !tr.hasAttribute('data-filtered-out')) ptReveal(tr); rtFlash(tr); }
      }
      function rtSyncBoard(board, e, id, action, rec) {
        var card = rtById(board, '.board-card[data-id]', id), m = rtMeta(e) || {};
        if (action === 'remove') { if (card) card.remove(); }
        else {
          var state = rtState(e, rec);
          var col = rtAll$(board, '.board-col').filter(function (c) { return rtSame(c.getAttribute('data-state'), state); })[0];
          // Same as PocBoardBlock: the name on top (title, else the key / caption), the key under it only when it differs.
          var keyText = rtKeyText(e, rec), titleText = rtRaw(m.title ? rec[m.title] : '') || keyText;
          if (rtSame(titleText, keyText)) keyText = '';
          if (!card) {
            var tpl = board.querySelector('template[data-poc-row-actions]');
            card = document.createElement('div');
            card.className = 'board-card';
            card.innerHTML = (titleText ? '<div class="cell-main">' + rtEsc(titleText) + '</div>' : '')
              + (keyText ? '<div class="cell-sub">' + rtEsc(keyText) + '</div>' : '')
              + (tpl ? '<div class="d-flex gap-2 mt-2">' + tpl.innerHTML + '</div>' : '');
          } else {
            var main = card.querySelector('.cell-main'), sub = card.querySelector('.cell-sub');
            if (main && titleText) main.textContent = titleText;
            if (sub) sub.textContent = keyText;
          }
          card.setAttribute('data-id', rec.id);
          card.setAttribute('data-state', state);
          if (col && card.parentElement !== col) col.appendChild(card);
          rtApplyWhen(card, state);
          rtFlash(card);
        }
        rtAll$(board, '.board-col').forEach(function (c) {
          var badge = c.querySelector('.board-col-head .badge');
          if (badge) badge.textContent = String(c.querySelectorAll('.board-card').length);
        });
      }
      function rtSteps(ol, e, state) {
        var tone = rtTone(e, state), items = rtAll$(ol, 'li'), index = -1;
        items.forEach(function (li, i) { if (rtSame(li.textContent, state)) index = i; });
        items.forEach(function (li, i) {
          li.classList.remove('done', 'current', 'rejected');
          if (index < 0) return;
          if (i < index) li.classList.add('done');
          else if (i === index) li.classList.add(tone === 'danger' ? 'rejected' : 'current');
        });
      }
      function rtHistoryHtml(e, id, state) {
        var list = (rtHistory[e] || {})[id] || [];
        if (!list.length)
          return '<li class="is-muted"><div class="tl-title">' + rtEsc(state || '–') + '</div><div class="tl-meta">Current status</div></li>';
        return list.map(function (h) {
          var meta = [h.by, h.at].filter(Boolean).join(' · ');
          return '<li><div class="tl-title">' + rtEsc(h.state) + '</div><div class="tl-meta">' + rtEsc(meta)
            + '</div>' + (h.note && h.note !== 'Created' ? '<div class="tl-note">' + rtEsc(h.note) + '</div>' : '') + '</li>';
        }).join('');
      }
      // Fill a detail host (the detail screen's .poc-detail, the list + detail panel) with one record.
      function rtFillDetail(host, e, rec) {
        var state = rtState(e, rec), m = rtMeta(e) || {};
        host.setAttribute('data-id', rec.id);
        rtAll$(host, '[data-poc-status]').forEach(function (el) { el.innerHTML = state ? rtBadge(e, state) : ''; });
        rtAll$(host, '[data-poc-key]').forEach(function (el) { el.textContent = rtKeyText(e, rec); });
        rtAll$(host, '[data-poc-title]').forEach(function (el) { el.textContent = rtRaw(m.title ? rec[m.title] : ''); });
        rtAll$(host, '[data-poc-steps]').forEach(function (ol) { rtSteps(ol, e, state); });
        rtAll$(host, 'dd[data-field]').forEach(function (dd) { dd.innerHTML = rtCell(e, dd.getAttribute('data-field'), rec, true); });
        rtKvEmpty(host, rec);
        var hist = host.id ? document.getElementById(host.id + '-history') : null;
        if (hist) hist.innerHTML = rtHistoryHtml(e, rec.id, state);
        rtApplyWhen(host, state);
      }
      // Empty fields of a detail (.kv) hide behind "Show N empty fields" (PocRenderKit.KeyValues writes the first
      // paint); a field the next step fills in shows up by itself. The toggle state (.kv.show-empty) is kept.
      function rtKvEmpty(host, rec) {
        rtAll$(host, 'dl.kv').forEach(function (dl) {
          var empty = 0;
          rtAll$(dl, 'dd[data-field]').forEach(function (dd) {
            var none = rtRaw(rec[dd.getAttribute('data-field')]).trim() === '', dt = dd.previousElementSibling;
            dd.classList.toggle('kv-empty', none);
            if (dt && dt.tagName === 'DT') dt.classList.toggle('kv-empty', none);
            if (none) empty++;
          });
          var btn = dl.nextElementSibling;
          if (!btn || !btn.hasAttribute('data-kv-toggle')) return;
          btn.hidden = !empty;
          btn.textContent = dl.classList.contains('show-empty') ? 'Hide empty fields' : 'Show ' + empty + ' empty field' + (empty === 1 ? '' : 's');
        });
      }
      document.addEventListener('click', function (ev) {
        var btn = ev.target.closest && ev.target.closest('[data-kv-toggle]'), dl = btn && btn.previousElementSibling;
        if (!dl || !dl.classList.contains('kv')) return;
        var open = dl.classList.toggle('show-empty');
        var empty = rtAll$(dl, 'dd.kv-empty').length;
        btn.textContent = open ? 'Hide empty fields' : 'Show ' + empty + ' empty field' + (empty === 1 ? '' : 's');
      });
      function rtDetailHosts(e) {
        return rtAll$(document, '.poc-detail[data-poc-entity="' + e + '"], [data-poc-detail-for][data-poc-entity="' + e + '"]');
      }
      function rtSync(e, id, action, rec) {
        rtAll$(document, 'table[data-poc-entity="' + e + '"]').forEach(function (t) {
          if (!t.hasAttribute('data-crud-table')) rtSyncTable(t, e, id, action, rec);
        });
        rtAll$(document, '.board[data-poc-entity="' + e + '"]').forEach(function (b) { rtSyncBoard(b, e, id, action, rec); });
        rtDetailHosts(e).forEach(function (host) {
          if (host.getAttribute('data-id') !== String(id)) return;
          if (action !== 'remove') { rtFillDetail(host, e, rec); return; }
          var next = (rtRecords[e] || [])[0];
          if (next) rtFillDetail(host, e, next); else host.removeAttribute('data-id');
        });
        rtAll$(document, '.library[data-poc-entity="' + e + '"]').forEach(function (lib) {
          var card = rtById(lib, '.lib-card[data-id]', id), facet = lib.getAttribute('data-poc-facet');
          if (card && action === 'remove') card.remove();
          else if (card && facet) card.setAttribute('data-facet', rtRaw(rec[facet]));
          rtLibraryFilter(lib);
        });
        rtAll$(document, '.calendar[data-poc-entity="' + e + '"]').forEach(function (cal) { rtCalendar(cal, e); });
        rtAll$(document, '.gallery[data-poc-entity="' + e + '"]').forEach(function (gal) { rtSyncGallery(gal, e, id, action, rec); });
      }

      // ---------------------------------------------------------------- card gallery (block "gallery")
      // The renderer wrote every card; data-gallery names the field keys a card shows ({ title, key, status, price,
      // facet, meta[], live[], free, posted }). A store change redraws that one card (a new one takes its buttons from the gallery's
      // template[data-poc-row-actions]), then search + chip + status filter run again. live[] = the states the card's
      // main button waits for: other records stay hidden until "Show all statuses" is on.
      function rtGallerySpec(gal) {
        if (!gal.__galSpec) { try { gal.__galSpec = JSON.parse(gal.getAttribute('data-gallery') || '{}'); } catch (err) { gal.__galSpec = {}; } }
        return gal.__galSpec;
      }
      // Same formula as PocGalleryBlock.Tone: sum of the char codes, modulo the number of .gal-tone-N colours.
      function rtGalleryTone(group) {
        var sum = 0, s = String(group || '');
        for (var i = 0; i < s.length; i++) sum += s.charCodeAt(i);
        return sum % 6;
      }
      // Free when the record's "free" flag (spec.free, e.g. Is Free) is on — giveaways often leave the price empty.
      function rtGalleryPrice(e, rec, key, freeKey) {
        var f = rtField(e, key), raw = rtRaw(rec[key]);
        if (freeKey && /^(true|1|yes)$/i.test(rtRaw(rec[freeKey]))) return 'Free';
        return f && f.type === 'money' && raw !== '' && Number(raw) === 0 ? 'Free' : pocStore.text(e, rec, key);
      }
      function rtGalleryMeta(e, rec, keys) {
        return (keys || []).map(function (k) {
          var v = pocStore.text(e, rec, k), f = rtField(e, k);
          if (v === '') return '';
          return f && f.type === 'user' ? '<span class="gal-person"><i class="bi bi-person" aria-hidden="true"></i>' + rtEsc(v) + '</span>' : '<span>' + rtEsc(v) + '</span>';
        }).filter(function (v) { return v !== ''; });
      }
      // The "…" menu of a card hides itself when no item in it applies to the card's state (same for "Owner only").
      function rtGalleryMore(host) {
        rtAll$(host, '.gal-more').forEach(function (more) {
          var any = rtAll$(more, '.dropdown-menu [data-poc-action]').some(function (b) { return !b.hidden; });
          var own = rtAll$(more, '.gal-owner [data-poc-action]').some(function (b) { return !b.hidden; });
          more.hidden = !any;
          rtAll$(more, '.gal-owner-head').forEach(function (h) { h.hidden = !own; });
        });
      }
      function rtGalleryLive(gal, state) {
        var live = rtGallerySpec(gal).live || [];
        return !live.length || live.some(function (s) { return rtSame(s, state); });
      }
      function rtFillGalleryCard(gal, card, e, rec) {
        var s = rtGallerySpec(gal), state = s.status ? rtRaw(rec[s.status]) : '';
        var name = rtRaw(s.title ? rec[s.title] : '') || rtKeyText(e, rec), facet = s.facet ? rtRaw(rec[s.facet]) : '';
        var meta = rtGalleryMeta(e, rec, s.meta);
        var price = s.price ? rtGalleryPrice(e, rec, s.price, s.free) : '';
        var actions = card.querySelector('.gal-actions');
        if (!actions) {
          var tpl = gal.querySelector('template[data-poc-row-actions]');
          if (tpl) { actions = document.createElement('div'); actions.className = 'gal-actions'; actions.innerHTML = tpl.innerHTML; }
        }
        card.setAttribute('data-id', rec.id);
        card.setAttribute('aria-label', name);
        if (state) card.setAttribute('data-state', state); else card.removeAttribute('data-state');
        if (s.facet) card.setAttribute('data-facet', facet);
        if (s.price) card.setAttribute('data-price', price === 'Free' ? '0' : rtRaw(rec[s.price]));
        if (s.posted) card.setAttribute('data-posted', rtRaw(rec[s.posted]));
        if (!card.hasAttribute('data-order')) {
          var first = rtAll$(gal, '.gal-card[data-order]').reduce(function (m, c) { return Math.min(m, Number(c.getAttribute('data-order')) || 0); }, 0);
          card.setAttribute('data-order', String(first - 1));
        }
        card.innerHTML = (s.person
            ? '<div class="gal-cover gal-person-cover gal-tone-' + rtGalleryTone(name) + '" aria-hidden="true"><span class="avatar gal-face">' + rtEsc(rtInitials(name || '?')) + '</span></div>'
            : '<div class="gal-cover gal-tone-' + rtGalleryTone(facet) + '" aria-hidden="true"><i class="bi bi-image"></i><span class="gal-cover-label">' + rtEsc(facet) + '</span></div>')
          + '<div class="gal-body"><div class="gal-top"><h3 class="gal-title">' + rtEsc(name) + '</h3>'
          + (state ? '<span class="gal-status">' + rtBadge(e, state) + '</span>' : '') + '</div>'
          + (s.price ? '<div class="gal-price' + (price === 'Free' ? ' is-free' : '') + '">' + rtEsc(price) + '</div>' : '')
          + (meta.length ? '<div class="gal-meta">' + meta.join('') + '</div>' : '')
          + '</div>';
        if (actions) { card.appendChild(actions); rtApplyWhen(actions, state); rtGalleryMore(actions); }
      }
      function rtSyncGallery(gal, e, id, action, rec) {
        var grid = gal.querySelector('.gal-grid'), card = grid && rtById(grid, '.gal-card[data-id]', id);
        if (!grid) return;
        if (action === 'remove') { if (card) card.remove(); }
        else {
          if (!card) {
            card = document.createElement('article');
            card.className = 'gal-card';
            card.setAttribute('role', 'listitem');
            card.tabIndex = 0;
            grid.insertBefore(card, grid.firstChild);
            var empty = grid.querySelector('.empty-state:not(.poc-noresults)');
            if (empty) empty.remove();
          }
          rtFillGalleryCard(gal, card, e, rec);
          rtFlash(card);
        }
        rtGallerySort(gal);
        rtGalleryFilter(gal);
      }
      // "Sort by" over the grid: Recommended = the renderer's order (new cards first), Newest = data-posted, price
      // up/down = data-price (Free counts as 0, no price goes last). Moves the cards, so search/filter stay as they are.
      function rtGallerySort(gal) {
        var grid = gal.querySelector('.gal-grid'), pick = gal.querySelector('[data-gal-sort]');
        if (!grid) return;
        var how = pick ? pick.value : '';
        var num = function (c, a) { return rtNum(c.getAttribute(a)); };
        var cards = rtAll$(grid, '.gal-card').sort(function (a, b) {
          if (how === 'price-asc' || how === 'price-desc') {
            var pa = num(a, 'data-price'), pb = num(b, 'data-price');
            if (pa === null || pb === null) { if (pa !== pb) return pa === null ? 1 : -1; }
            else if (pa !== pb) return how === 'price-asc' ? pa - pb : pb - pa;
          } else if (how === 'newest') {
            var ta = a.getAttribute('data-posted') || '', tb = b.getAttribute('data-posted') || '';
            if (ta !== tb) return ta < tb ? 1 : -1;
          }
          return (num(a, 'data-order') || 0) - (num(b, 'data-order') || 0);
        });
        cards.forEach(function (c) { grid.appendChild(c); });
        var none = grid.querySelector('.poc-noresults');
        if (none) grid.appendChild(none);
      }
      function rtGalleryFilter(gal) {
        var grid = gal.querySelector('.gal-grid'), e = gal.getAttribute('data-poc-entity');
        if (!grid) return;
        var box = gal.querySelector('[data-gal-search]'), q = box ? box.value.trim().toLowerCase() : '';
        var chip = gal.querySelector('.gal-chip.is-on'), want = chip ? chip.getAttribute('data-gal-facet') : '';
        var all = gal.querySelector('[data-gal-all]'), every = !!(all && all.checked);
        var shown = 0, cards = rtAll$(grid, '.gal-card');
        cards.forEach(function (card) {
          var ok = (!q || card.textContent.toLowerCase().indexOf(q) >= 0) && (!want || rtSame(want, card.getAttribute('data-facet')))
            && (every || rtGalleryLive(gal, card.getAttribute('data-state')));
          card.hidden = !ok;
          if (ok) shown++;
        });
        var count = gal.querySelector('.gal-count');
        if (count && e) count.textContent = shown + ' ' + ((rtMeta(e) || {}).plural || '');
        var none = grid.querySelector('.poc-noresults');
        if (!shown && cards.length) {
          if (!none) {
            none = document.createElement('div');
            none.className = 'empty-state poc-noresults';
            none.innerHTML = '<i class="bi bi-search" aria-hidden="true"></i><h3>Nothing matches</h3><p>Try another search or another filter.</p>';
            grid.appendChild(none);
          }
        } else if (none) none.remove();
      }
      document.addEventListener('input', function (ev) {
        var box = rtOn && ev.target.closest && ev.target.closest('.gallery [data-gal-search]');
        if (box) rtGalleryFilter(box.closest('.gallery'));
      });
      document.addEventListener('change', function (ev) {
        var all = rtOn && ev.target.closest && ev.target.closest('.gallery [data-gal-all]');
        if (all) rtGalleryFilter(all.closest('.gallery'));
        var sort = rtOn && ev.target.closest && ev.target.closest('.gallery [data-gal-sort]');
        if (sort) rtGallerySort(sort.closest('.gallery'));
      });

      // Item page of a gallery card (#pocItem): what a shop's product page shows — large cover, price, facts, a seller
      // card (who, how many other items on offer), description — then every action of the card (menu items flattened)
      // plus the screen's detail-header actions (.gal-detail-actions), shown by status, in the order a shop uses: the
      // buyer's buttons first (the primary one large), the owner's edit/delete under "Owner only" (.gal-owner on the
      // card / in .gal-detail-actions), a report action as a quiet link at the end — never six equal buttons in one
      // row. All fields stay one click away under "All details". The buttons are
      // the real ones (same data-poc-action, inside a [data-id] host), so they run exactly like on the card. A click
      // on one first closes this dialog and only then lets the click through, so the form / confirm dialog it opens
      // never stacks on top of this one.
      var rtCreatorName = /\b(created|posted|submitted|requested|raised|reported|uploaded|owner|seller|author|requester|creator|applicant)\b/i;
      function rtShowGalleryItem(gal, id) {
        var e = gal.getAttribute('data-poc-entity'), rec = pocStore.get(e, id), m = rtMeta(e), s = rtGallerySpec(gal);
        if (!rec || !m) return false;
        var state = rtState(e, rec), facet = s.facet ? rtRaw(rec[s.facet]) : '';
        var name = rtRaw(s.title ? rec[s.title] : '') || rtKeyText(e, rec);
        var fields = rtFields(e);
        var about = fields.filter(function (f) { return f.type === 'longtext' && !f.system && rtRaw(rec[f.key]) !== ''; })[0];
        var owner = fields.filter(function (f) { return f.type === 'user' && rtCreatorName.test(f.name) && rtRaw(rec[f.key]) !== ''; })[0];
        var facts = [];
        if (s.facet && facet) facts.push([rtField(e, s.facet).name, rtEsc(facet)]);
        (s.meta || []).forEach(function (k) {
          var f = rtField(e, k);
          if (f && f !== owner && f.type !== 'user' && rtRaw(rec[k]) !== '') facts.push([f.name, rtCell(e, k, rec, true)]);
        });
        var card = rtById(gal, '.gal-card[data-id]', id), cardBar = card && card.querySelector('.gal-actions');
        var extra = gal.querySelector('.gal-detail-actions');
        var el = rtModal('pocItem',
          '<div class="modal-dialog modal-xl modal-dialog-centered modal-dialog-scrollable"><div class="modal-content">'
          + '<div class="modal-header"><h5 class="modal-title" id="pocItemTitle"></h5>'
          + '<button type="button" class="btn-close" data-bs-dismiss="modal" aria-label="Close"></button></div>'
          + '<div class="modal-body" data-item-body></div></div></div>');
        el.querySelector('.modal-title').innerHTML = rtEsc(name) + (state ? ' ' + rtBadge(e, state) : '');
        var html = '<div class="gal-item"><div class="gal-cover gal-item-cover gal-tone-' + rtGalleryTone(facet) + '" aria-hidden="true"><i class="bi bi-image"></i><span class="gal-cover-label">' + rtEsc(facet) + '</span></div>'
          + '<div class="gal-item-info">'
          + (s.price ? '<div class="gal-price gal-item-price">' + rtEsc(rtGalleryPrice(e, rec, s.price, s.free)) + '</div>' : '')
          + (facts.length ? '<dl class="gal-item-facts">' + facts.map(function (p) { return '<dt>' + rtEsc(p[0]) + '</dt><dd>' + p[1] + '</dd>'; }).join('') + '</dl>' : '')
          + (owner ? rtGallerySeller(e, rec, owner, s) : '')
          + '<div class="gal-item-actions" data-id="' + rtEsc(rec.id) + '" data-state="' + rtEsc(state) + '">'
          + '<div class="gal-item-buy"></div><div class="gal-item-own"><span class="gal-item-group">Owner only</span></div><div class="gal-item-flag"></div></div>'
          + (about ? '<p class="gal-item-about">' + rtEsc(rtRaw(rec[about.key])) + '</p>' : '')
          + '</div></div>'
          + '<details class="gal-item-more"><summary>All details</summary><dl class="kv">' + fields.map(function (f) {
            return '<dt>' + rtEsc(f.name) + '</dt><dd data-field="' + rtEsc(f.key) + '">' + rtCell(e, f.key, rec, true) + '</dd>';
          }).join('') + '</dl>'
          + (m.status ? '<h6 class="mt-4">History</h6><ul class="timeline">' + rtHistoryHtml(e, rec.id, state) + '</ul>' : '')
          + '</details>';
        el.querySelector('[data-item-body]').innerHTML = html;
        var bar = el.querySelector('.gal-item-actions'), buttons = [];
        if (cardBar) buttons = buttons.concat(rtAll$(cardBar, '[data-poc-action]'));
        if (extra) buttons = buttons.concat(rtAll$(extra, '[data-poc-action]'));
        var groups = { buy: bar.querySelector('.gal-item-buy'), own: bar.querySelector('.gal-item-own'), flag: bar.querySelector('.gal-item-flag') };
        buttons.forEach(function (b) {
          var copy = b.cloneNode(true), label = (b.textContent || '').trim();
          copy.classList.remove('dropdown-item', 'btn-sm');
          if (!copy.classList.contains('btn')) copy.classList.add('btn', 'btn-outline-secondary');
          if (rtFlagLabel.test(label)) {
            copy.className = copy.className.replace(/\bbtn-(outline-)?\w+\b/g, '').trim();
            copy.classList.add('btn', 'btn-link', 'btn-sm', 'gal-item-flag-link');
            if (!copy.querySelector('.bi')) copy.insertAdjacentHTML('afterbegin', '<i class="bi bi-flag" aria-hidden="true"></i> ');
            groups.flag.appendChild(copy);
          } else if (b.closest('.gal-owner')) {
            copy.classList.add('btn-sm');
            groups.own.appendChild(copy);
          } else {
            if (copy.classList.contains('btn-primary')) copy.classList.add('btn-lg');
            groups.buy.appendChild(copy);
          }
        });
        rtApplyWhen(bar, state);
        var live = function (host) { return rtAll$(host, '[data-poc-action]').some(function (b) { return !b.hidden; }); };
        Object.keys(groups).forEach(function (k) { groups[k].hidden = !live(groups[k]); });
        bar.hidden = !live(bar);
        return rtShow(el);
      }
      var rtFlagLabel = /\b(report|flag|complain)\w*\b/i;
      // Seller card of the item page: avatar + name, the role the field names (Created By, Seller…) and how many other
      // records of the same person are on offer (the "live" states) — the shop's "other items from this seller".
      function rtGallerySeller(e, rec, owner, s) {
        var who = rtRaw(rec[owner.key]), m = rtMeta(e) || {};
        var more = (rtRecords[e] || []).filter(function (r) {
          if (r.id === rec.id || !rtSame(rtRaw(r[owner.key]), who)) return false;
          var st = m.status ? rtRaw(r[m.status]) : '';
          return !(s.live || []).length || (s.live || []).some(function (l) { return rtSame(l, st); });
        }).length;
        return '<div class="gal-seller"><span class="avatar">' + rtEsc(rtInitials(who)) + '</span><div class="gal-seller-text">'
          + '<div class="gal-seller-name">' + rtEsc(who) + '</div><div class="gal-seller-sub">' + rtEsc(owner.name)
          + (more ? ' · ' + more + ' other ' + rtEsc(rtNoun(e, more !== 1)) + ' on offer' : '') + '</div></div></div>';
      }
      window.pocShowGalleryItem = function (galOrId, id) {
        var gal = typeof galOrId === 'string' ? document.getElementById(galOrId) : galOrId;
        return gal ? rtShowGalleryItem(gal, id) : false;
      };
      var rtItemPass = null;
      document.addEventListener('click', function (ev) {
        if (!rtOn || !ev.target.closest) return;
        var b = ev.target.closest('#pocItem .gal-item-actions [data-poc-action]');
        if (!b || b === rtItemPass) return;
        ev.preventDefault();
        ev.stopImmediatePropagation();
        var el = document.getElementById('pocItem');
        var go = function () { rtItemPass = b; try { b.click(); } finally { rtItemPass = null; } };
        if (el && window.bootstrap && window.bootstrap.Modal && el.classList.contains('show')) {
          el.addEventListener('hidden.bs.modal', go, { once: true });
          window.bootstrap.Modal.getOrCreateInstance(el).hide();
        } else go();
      }, true);
      document.addEventListener('click', function (ev) {
        if (!rtOn || !ev.target.closest) return;
        var chip = ev.target.closest('.gallery .gal-chip');
        if (chip) {
          var gal = chip.closest('.gallery');
          rtAll$(gal, '.gal-chip').forEach(function (c) { var on = c === chip; c.classList.toggle('is-on', on); c.setAttribute('aria-pressed', on ? 'true' : 'false'); });
          rtGalleryFilter(gal);
          return;
        }
        // A click on the card (not on one of its buttons) opens the record: the design's detail screen when the
        // card's view action leads to one, else the item page.
        var card = ev.target.closest('.gallery .gal-card[data-id]');
        if (!card || ev.target.closest('button, a, input, select, .dropdown-menu')) return;
        var view = card.querySelector('[data-poc-kind="view"][data-poc-open]');
        if (view && !view.hidden) view.click();
        else if (!rtShowGalleryItem(card.closest('.gallery'), card.getAttribute('data-id')))
          pocShowRecord(card.closest('.gallery').getAttribute('data-poc-entity'), card.getAttribute('data-id'));
      });
      document.addEventListener('keydown', function (ev) {
        var card = rtOn && ev.key === 'Enter' && ev.target.classList && ev.target.classList.contains('gal-card') ? ev.target : null;
        if (card) { ev.preventDefault(); card.click(); }
      });

      // ---------------------------------------------------------------- KPIs, charts, calendar from the store
      function rtWhere(e, where) {
        return (rtRecords[e] || []).filter(function (r) {
          return Object.keys(where || {}).every(function (name) {
            var f = rtField(e, name);
            return rtSame(rtRaw(r[f ? f.key : name]), where[name]);
          });
        });
      }
      function rtAggregate(e, where, agg, field) {
        var list = rtWhere(e, where);
        if (agg !== 'sum' && agg !== 'avg') return list.length;
        var f = rtField(e, field), values = list.map(function (r) { return rtNum(r[f ? f.key : field]); }).filter(function (n) { return n !== null; });
        if (!values.length) return 0;
        var sum = values.reduce(function (a, b) { return a + b; }, 0);
        return agg === 'sum' ? sum : Math.round((sum / values.length) * 100) / 100;
      }
      // A KPI with a target (PocKpisBlock.GoalTone / Bullet): met → good, short by ≤ 10% → warn, else bad;
      // the bullet's scale is 115% of the larger of value and target.
      function rtGoalTone(value, target, lower) {
        if (lower) return value <= target ? 'good' : value <= target * 1.1 ? 'warn' : 'bad';
        return value >= target ? 'good' : value >= target * 0.9 ? 'warn' : 'bad';
      }
      function rtGoal(card, value, target, lower) {
        if (!card || isNaN(target)) return;
        var tone = rtGoalTone(value, target, lower);
        [card, card.querySelector('.kpi-icon')].forEach(function (n) {
          if (!n) return;
          n.classList.remove('is-good', 'is-warn', 'is-bad');
          n.classList.add('is-' + tone);
        });
        var scale = Math.max(value, target, 0.0001) * 1.15, pct = function (v) { return Math.min(100, Math.max(0, v / scale * 100)); };
        var fill = card.querySelector('.kpi-bullet-fill'), mark = card.querySelector('.kpi-bullet-mark');
        if (fill) fill.style.width = (Math.round(pct(Math.max(0, value)) * 10) / 10) + '%';
        if (mark) mark.style.left = (Math.round(pct(target) * 10) / 10) + '%';
      }
      function rtLive() {
        rtAll$(document, '[data-poc-metric]').forEach(function (el) {
          var spec;
          try { spec = JSON.parse(el.getAttribute('data-poc-metric')); } catch (err) { return; }
          var e = rtEntityOf(spec.object);
          if (!e || !rtRecords[e]) return;
          var value = rtAggregate(e, spec.where, spec.aggregate, spec.field);
          var text = rtFmtNum(value) + (spec.suffix || '');
          if (el.textContent !== text) { el.textContent = text; rtFlash(el); }
          if (spec.target != null) rtGoal(el.closest('.kpi'), value, +spec.target, spec.better === 'lower');
        });
        rtAll$(document, '[data-chart]').forEach(function (el) {
          var spec;
          try { spec = JSON.parse(el.getAttribute('data-chart')); } catch (err) { return; }
          var src = spec && spec.source, e = src && rtEntityOf(src.object);
          if (!e || !rtRecords[e]) return;
          var group = rtField(e, src.groupBy);
          if (!group) return;
          var labels = (spec.labels || []).slice();
          (rtRecords[e] || []).forEach(function (r) {
            var v = rtRaw(r[group.key]);
            if (v && !labels.some(function (l) { return rtSame(l, v); })) labels.push(v);
          });
          var data = labels.map(function (l) { var w = {}; w[group.key] = l; return rtAggregate(e, w, src.aggregate, src.field); });
          if (spec.type === 'hbar' || spec.type === 'pareto' || spec.type === 'waterfall') {   // PocChartBlock.Ranked
            var pairs = labels.map(function (l, i) { return [l, data[i]]; }).sort(function (a, b) { return b[1] - a[1]; });
            labels = pairs.map(function (p) { return p[0]; });
            data = pairs.map(function (p) { return p[1]; });
          }
          var start = spec.start, se = src.start && rtEntityOf(src.start.object);
          if (se && rtRecords[se])
            start = { label: (spec.start && spec.start.label) || src.start.label || 'Total', value: rtAggregate(se, src.start.where, src.start.aggregate, src.start.field) };
          if (JSON.stringify(data) === JSON.stringify(spec.data) && JSON.stringify(labels) === JSON.stringify(spec.labels)
            && JSON.stringify(start) === JSON.stringify(spec.start)) return;
          spec.labels = labels;
          spec.data = data;
          if (start) spec.start = start;
          el.setAttribute('data-chart', JSON.stringify(spec));
          if (window.pocChart) window.pocChart(el, spec);
        });
      }
      function rtCalendar(cal, e) {
        if (!window.pocCalendar) return;
        var m = rtMeta(e) || {}, dateKey = cal.getAttribute('data-poc-date');
        if (!dateKey) return;
        var events = (rtRecords[e] || []).filter(function (r) { return rtRaw(r[dateKey]).length >= 10; }).map(function (r) {
          return { id: r.id, date: rtRaw(r[dateKey]).slice(0, 10), title: rtRaw(m.title ? r[m.title] : '') || rtKeyText(e, r), tone: m.status ? rtTone(e, rtState(e, r)) : 'info' };
        });
        var opts = (cal.__pocCal && cal.__pocCal.opts) || {}, next = {};
        for (var k in opts) if (k !== 'month') next[k] = opts[k];
        next.events = events;
        if (!next.onEventClick) next.onEventClick = function (ev) { pocShowRecord(e, ev.id); };
        window.pocCalendar(cal, next);
      }

      // ---------------------------------------------------------------- search, filters, library facets
      function rtLibraryFilter(lib) {
        var grid = lib.querySelector('.lib-grid'), e = lib.getAttribute('data-poc-entity');
        if (!grid) return;
        var search = lib.querySelector('[data-poc-search]'), q = search ? search.value.trim().toLowerCase() : '';
        var tree = lib.querySelector('.facet-tree'), ids = tree && window.pocTree ? window.pocTree.selected(tree) : [];
        var shown = 0;
        rtAll$(grid, '.lib-card').forEach(function (card) {
          var ok = (!q || card.textContent.toLowerCase().indexOf(q) >= 0)
            && (!ids.length || ids.some(function (id) { return rtSame(id, card.getAttribute('data-facet')); }));
          card.hidden = !ok;
          if (ok) shown++;
        });
        var count = lib.querySelector('.lib-count');
        if (count && e) count.textContent = shown + ' ' + ((rtMeta(e) || {}).plural || '');
        var chips = lib.querySelector('.lib-chips');
        if (chips && tree && window.pocTree) {
          chips.innerHTML = window.pocTree.selectedNodes(tree).map(function (n) {
            return '<span class="filter-chip">' + rtEsc(n.label) + '<button type="button" data-facet-chip="' + rtEsc(n.id)
              + '" data-no-toast aria-label="Remove filter ' + rtEsc(n.label) + '"><i class="bi bi-x" aria-hidden="true"></i></button></span>';
          }).join('');
        }
        var none = grid.querySelector('.poc-noresults');
        if (!shown && rtAll$(grid, '.lib-card').length) {
          if (!none) {
            none = document.createElement('div');
            none.className = 'empty-state poc-noresults';
            none.innerHTML = '<i class="bi bi-search" aria-hidden="true"></i><h3>Nothing matches</h3><p>Try another search or clear the filters.</p>';
            grid.appendChild(none);
          }
        } else if (none) none.remove();
      }
      // Table search / filters / sort / pages belong to the data-table kit (table.js); the library grid is here.
      document.addEventListener('input', function (ev) {
        var box = rtOn && ev.target.closest && ev.target.closest('.library [data-poc-search]');
        if (box) rtLibraryFilter(box.closest('.library'));
      });
      document.addEventListener('poc:treechange', function (ev) {
        var lib = rtOn && ev.target.closest && ev.target.closest('.library[data-poc-entity]');
        if (lib) rtLibraryFilter(lib);
      });

      // ---------------------------------------------------------------- dialogs: confirm + record view
      function rtModal(id, html) {
        var el = document.getElementById(id);
        if (!el) {
          el = document.createElement('div');
          el.className = 'modal fade';
          el.id = id;
          el.tabIndex = -1;
          el.setAttribute('aria-hidden', 'true');
          el.setAttribute('aria-labelledby', id + 'Title');
          el.innerHTML = html;
          document.body.appendChild(el);
        }
        return el;
      }
      function rtShow(el) {
        if (window.bootstrap && window.bootstrap.Modal) { window.bootstrap.Modal.getOrCreateInstance(el).show(); return true; }
        return false;
      }
      function pocConfirm(opts) {
        opts = opts || {};
        var el = rtModal('pocConfirm',
          '<div class="modal-dialog modal-dialog-centered"><div class="modal-content">'
          + '<div class="modal-header"><h5 class="modal-title" id="pocConfirmTitle"></h5><button type="button" class="btn-close" data-bs-dismiss="modal" aria-label="Close"></button></div>'
          + '<div class="modal-body"><p class="mb-0" data-confirm-text></p><div class="mt-3" data-confirm-reason hidden><label class="form-label" for="pocConfirmReason">Reason <span class="text-muted">(optional)</span></label>'
          + '<textarea class="form-control" id="pocConfirmReason" rows="3"></textarea></div></div>'
          + '<div class="modal-footer"><button type="button" class="btn btn-outline-secondary" data-bs-dismiss="modal">Cancel</button><button type="button" class="btn" data-confirm-ok></button></div>'
          + '</div></div>');
        el.querySelector('.modal-title').textContent = opts.title || 'Are you sure?';
        el.querySelector('[data-confirm-text]').textContent = opts.text || '';
        el.querySelector('[data-confirm-reason]').hidden = !opts.reason;
        el.querySelector('#pocConfirmReason').value = '';
        var ok = el.querySelector('[data-confirm-ok]');
        ok.className = 'btn ' + (opts.danger ? 'btn-danger' : 'btn-primary');
        ok.textContent = opts.confirm || 'Confirm';
        return new Promise(function (resolve) {
          if (!window.bootstrap || !window.bootstrap.Modal) { resolve({ ok: window.confirm(opts.title || 'Are you sure?'), reason: '' }); return; }
          var done = false;
          function finish(result) { if (done) return; done = true; ok.onclick = null; el.removeEventListener('hidden.bs.modal', onHide); resolve(result); }
          function onHide() { finish({ ok: false, reason: '' }); }
          ok.onclick = function () {
            var reason = el.querySelector('#pocConfirmReason').value.trim();
            finish({ ok: true, reason: reason });
            window.bootstrap.Modal.getOrCreateInstance(el).hide();
          };
          el.addEventListener('hidden.bs.modal', onHide);
          rtShow(el);
        });
      }
      window.pocConfirm = pocConfirm;
      function pocShowRecord(e, id) {
        var rec = pocStore.get(e, id), m = rtMeta(e);
        if (!rec || !m) return false;
        var el = rtModal('pocRecord',
          '<div class="modal-dialog modal-lg modal-dialog-centered modal-dialog-scrollable"><div class="modal-content">'
          + '<div class="modal-header"><div><h5 class="modal-title" id="pocRecordTitle"></h5><div class="page-sub" data-record-sub></div></div>'
          + '<button type="button" class="btn-close" data-bs-dismiss="modal" aria-label="Close"></button></div>'
          + '<div class="modal-body" data-record-body></div>'
          + '<div class="modal-footer"><button type="button" class="btn btn-outline-secondary" data-bs-dismiss="modal">Close</button></div></div></div>');
        var state = rtState(e, rec);
        el.querySelector('.modal-title').innerHTML = rtEsc(rtKeyText(e, rec)) + (state ? ' ' + rtBadge(e, state) : '');
        el.querySelector('[data-record-sub]').textContent = rtRaw(m.title ? rec[m.title] : '') || m.name;
        var body = '<dl class="kv">' + rtFields(e).map(function (f) {
          return '<dt>' + rtEsc(f.name) + '</dt><dd data-field="' + rtEsc(f.key) + '">' + rtCell(e, f.key, rec, true) + '</dd>';
        }).join('') + '</dl>';
        if (m.status) body += '<h6 class="mt-4">History</h6><ul class="timeline">' + rtHistoryHtml(e, rec.id, state) + '</ul>';
        el.querySelector('[data-record-body]').innerHTML = body;
        return rtShow(el);
      }
      window.pocShowRecord = pocShowRecord;

      // ---------------------------------------------------------------- default behaviour of design actions
      // True when the runtime gives this button its behaviour (and its feedback), so the generic click-toast
      // stays quiet. Read at click time by the feedback handler above.
      function rtOwns(b) {
        if (!rtOn || !b || !b.getAttribute) return false;
        var kind = b.getAttribute('data-poc-kind'), e = b.getAttribute('data-poc-entity');
        if (!e || !rtRecords[e] || b.hasAttribute('data-bs-toggle')) return false;
        return kind === 'transition' || kind === 'delete' || kind === 'view' || kind === 'export';
      }
      function rtTargets(b) {
        var host = b.closest('[data-id]');
        if (host) return [host.getAttribute('data-id')];
        var bar = b.closest('.bulk-bar[data-bulk-for]');
        if (bar && window.pocBulk) return window.pocBulk.selected(bar.getAttribute('data-bulk-for'));
        return [];
      }
      function rtLabel(b) { return (b.textContent || '').trim() || b.getAttribute('aria-label') || 'Action'; }
      function rtSubject(e, ids) {
        return ids.length === 1 ? (rtMeta(e) || {}).name + ' ' + rtKeyText(e, pocStore.get(e, ids[0])) : ids.length + ' ' + rtNoun(e, true);
      }
      function rtDoTransition(b, e, ids) {
        var to = b.getAttribute('data-to'), from = b.getAttribute('data-from'), label = rtLabel(b);
        if (!to || !ids.length) { toast(label); return; }
        var run = function (reason) {
          var moved = 0, skipped = 0;
          ids.forEach(function (id) {
            var rec = pocStore.get(e, id);
            if (!rec) return;
            if (from && !rtSame(rtState(e, rec), from)) { skipped++; return; }
            pocStore.transition(e, id, to, { note: reason });
            moved++;
          });
          var bar = b.closest('.bulk-bar[data-bulk-for]');
          if (bar && window.pocBulk) window.pocBulk.clear(bar.getAttribute('data-bulk-for'));
          if (!moved) { toast('Only ' + from + ' ' + rtNoun(e, true) + ' can be changed this way.'); return; }
          toast((moved === 1 && ids.length === 1 ? rtSubject(e, ids) + ' is' : moved + ' ' + rtNoun(e, moved > 1) + (moved > 1 ? ' are' : ' is'))
            + ' now ' + to + (skipped ? ' (' + skipped + ' skipped: not ' + from + ')' : ''));
        };
        if (rtTone(e, to) !== 'danger') { run(''); return; }
        pocConfirm({ title: label + ' ' + rtSubject(e, ids) + '?', text: 'The ' + (ids.length > 1 ? rtNoun(e, true) + ' move' : rtNoun(e) + ' moves') + ' to ' + to + '.',
                     confirm: label, danger: true, reason: true })
          .then(function (r) { if (r.ok) run(r.reason); });
      }
      function rtDoDelete(b, e, ids) {
        if (!ids.length) { toast(rtLabel(b)); return; }
        var label = rtLabel(b), subject = rtSubject(e, ids);
        pocConfirm({ title: label + ' ' + subject + '?', text: 'This cannot be undone.', confirm: label, danger: true })
          .then(function (r) {
            if (!r.ok) return;
            ids.forEach(function (id) { pocStore.remove(e, id); });
            toast(subject + ' deleted');
          });
      }
      function rtDoExport(e) {
        var fields = rtFields(e), rows = [fields.map(function (f) { return f.name; })];
        (rtRecords[e] || []).forEach(function (r) { rows.push(fields.map(function (f) { return rtRaw(r[f.key]); })); });
        var csv = rows.map(function (row) {
          return row.map(function (v) { return /[",\n]/.test(v) ? '"' + v.replace(/"/g, '""') + '"' : v; }).join(',');
        }).join('\n');
        try {
          var a = document.createElement('a');
          a.href = URL.createObjectURL(new Blob(['﻿' + csv], { type: 'text/csv;charset=utf-8' }));
          a.download = ((rtMeta(e) || {}).plural || e).replace(/\s+/g, '-').toLowerCase() + '.csv';
          document.body.appendChild(a);
          a.click();
          setTimeout(function () { URL.revokeObjectURL(a.href); a.remove(); }, 0);
        } catch (err) { /* no download in this browser: the toast still reports it */ }
        toast('Exported ' + (rows.length - 1) + ' ' + rtNoun(e, rows.length - 1 !== 1));
      }
      // A button that opens another screen (data-poc-open): the detail screen shows the clicked record, the form
      // screen opens pre-filled for an edit and empty for a create.
      function rtOpenInto(view, e, id, kind) {
        var section = rtAll$(document, '.page-view').filter(function (s) { return rtSame(s.getAttribute('data-view'), view); })[0];
        if (!section) return;
        var rec = id ? pocStore.get(e, id) : null;
        rtAll$(section, '.poc-detail[data-poc-entity="' + e + '"]').forEach(function (host) { if (rec) rtFillDetail(host, e, rec); });
        rtAll$(section, 'form[data-poc-form="' + e + '"]').forEach(function (form) { rtPrepareForm(form, e, kind === 'edit' ? rec : null); });
      }
      document.addEventListener('click', function (ev) {
        var b = rtOn && ev.target.closest && ev.target.closest('[data-poc-action]');
        if (!b || b.disabled || b.type === 'submit' || b.closest('.wizard-foot')) return;
        if (pocActionHandlers[b.getAttribute('data-poc-action')]) return;   // the logic script owns this task
        var e = b.getAttribute('data-poc-entity');
        if (!e || !rtRecords[e]) return;
        var kind = b.getAttribute('data-poc-kind'), ids = rtTargets(b);
        if (b.hasAttribute('data-poc-open')) { rtOpenInto(b.getAttribute('data-poc-open'), e, ids[0], kind); return; }
        if (b.hasAttribute('data-bs-toggle')) return;                        // a modal form: filled on show.bs.modal
        if (kind === 'transition') rtDoTransition(b, e, ids);
        else if (kind === 'delete') rtDoDelete(b, e, ids);
        else if (kind === 'export') rtDoExport(e);
        else if (kind === 'view') { if (!ids.length || !pocShowRecord(e, ids[0])) toast(rtLabel(b)); }
      });
      document.addEventListener('click', function (ev) {
        var chip = rtOn && ev.target.closest && ev.target.closest('[data-facet-chip]');
        if (!chip) return;
        var lib = chip.closest('.library'), tree = lib && lib.querySelector('.facet-tree');
        if (tree && window.pocTree) window.pocTree.uncheck(tree, chip.getAttribute('data-facet-chip'));
      });

      // ---------------------------------------------------------------- forms
      function rtPrepareForm(form, e, rec) {
        form.reset();
        form.classList.remove('was-validated');
        rtAll$(form, '.poc-form-error').forEach(function (x) { x.remove(); });
        rtAll$(form, '[name]').forEach(function (f) { if (f.setCustomValidity) f.setCustomValidity(''); });
        var title = form.querySelector('.modal-title'), m = rtMeta(e) || {};
        if (title) title.textContent = (rec ? 'Edit ' : 'Add ') + (m.name || '');   // same wording as the CRUD engine
        if (!rec) { form.removeAttribute('data-editing'); return; }
        form.setAttribute('data-editing', rec.id);
        rtAll$(form, '[name]').forEach(function (f) {
          var v = rec[f.getAttribute('name')];
          if (v == null || f.type === 'file') return;
          if (f.type === 'checkbox') f.checked = /^(true|1|yes)$/i.test(String(v));
          else if (f.tagName === 'SELECT') {
            var raw = rtRaw(v), opt = rtAll$(f, 'option').filter(function (o) { return rtSame(o.value, raw); })[0];
            if (!opt && raw) { opt = document.createElement('option'); opt.textContent = raw; f.appendChild(opt); }
            if (opt) f.value = opt.value;
          } else if (f.type === 'date') f.value = rtRaw(v).slice(0, 10);
          else f.value = rtRaw(v);
        });
      }
      function rtFormValues(root) {
        var values = {};
        rtAll$(root, '[name]').forEach(function (f) {
          var k = f.getAttribute('name');
          if (f.disabled || !k) return;
          if (f.type === 'checkbox') values[k] = f.checked;
          else if (f.type === 'file') values[k] = f.files && f.files[0] ? f.files[0].name : '';
          else if (f.type === 'number') values[k] = f.value === '' ? '' : Number(f.value);
          else values[k] = f.value;
        });
        return values;
      }
      function rtFormError(form, message) {
        rtAll$(form, '.poc-form-error').forEach(function (x) { x.remove(); });
        var box = document.createElement('div');
        box.className = 'alert alert-danger poc-form-error';
        box.setAttribute('role', 'alert');
        box.textContent = message;
        form.insertBefore(box, form.firstChild);
      }
      // Validate with the field rules on the inputs, then the business hooks; returns the values or null.
      function rtValidate(form, root, e) {
        rtAll$(form, '.poc-form-error').forEach(function (x) { x.remove(); });
        rtAll$(root, '[name]').forEach(function (f) { if (f.setCustomValidity) f.setCustomValidity(''); });
        var fields = rtAll$(root, 'input, select, textarea').filter(function (f) { return f.willValidate; });
        var bad = fields.filter(function (f) { return !f.checkValidity(); });
        form.classList.add('was-validated');
        if (bad.length) { bad[0].focus(); return null; }
        var values = rtFormValues(root), hooks = rtFormHooks[e] || {};
        if (typeof hooks.validate === 'function') {
          var verdict = hooks.validate(values, { editing: form.getAttribute('data-editing') });
          if (typeof verdict === 'string' && verdict) { rtFormError(form, verdict); return null; }
          if (verdict && typeof verdict === 'object' && Object.keys(verdict).length) {
            var first = null;
            Object.keys(verdict).forEach(function (k) {
              var f = root.querySelector('[name="' + k + '"]');
              if (!f) { rtFormError(form, verdict[k]); return; }
              f.setCustomValidity(verdict[k]);
              var fb = f.getAttribute('aria-describedby') && document.getElementById(f.getAttribute('aria-describedby').split(' ')[0]);
              if (fb) fb.textContent = verdict[k];
              f.addEventListener('input', function clear() { f.setCustomValidity(''); f.removeEventListener('input', clear); });
              if (!first) first = f;
            });
            if (first) first.focus();
            return null;
          }
        }
        if (typeof hooks.beforeSave === 'function') {
          var changed = hooks.beforeSave(values, { editing: form.getAttribute('data-editing') });
          if (changed && typeof changed === 'object') values = changed;
        }
        return values;
      }
      function rtListView(e, except) {
        return rtAll$(document, '.page-view').filter(function (s) {
          return s !== except && s.querySelector('table[data-poc-entity="' + e + '"], .board[data-poc-entity="' + e + '"], .library[data-poc-entity="' + e + '"]');
        })[0] || null;
      }
      function rtSave(form, root, e, submitter) {
        var values = rtValidate(form, root, e);
        if (!values) return null;
        var editing = form.getAttribute('data-editing'), rec = editing ? pocStore.update(e, editing, values) : pocStore.add(e, values);
        if (!rec) return null;
        var to = submitter && submitter.getAttribute('data-poc-kind') === 'transition' ? submitter.getAttribute('data-to') : '';
        if (to) rec = pocStore.transition(e, rec.id, to) || rec;
        var hooks = rtFormHooks[e] || {};
        if (typeof hooks.afterSave === 'function') hooks.afterSave(rtClone(rec), { editing: editing });
        toast((rtMeta(e) || {}).name + ' ' + rtKeyText(e, rec) + (to ? ' is now ' + to : editing ? ' saved' : ' created'));
        return rec;
      }
      function rtAfterPageSave(form, e, rec) {
        var view = form.closest('.page-view'), list = rtListView(e, view);
        rtPrepareForm(form, e, null);
        if (list && window.pocNavigate) {
          window.pocNavigate(list.getAttribute('data-view'));
          var row = rec && rtById(list, '[data-id]', rec.id);
          if (row && row.matches('.split-list tr') && window.pocSelect) window.pocSelect(row.closest('table'), rec.id);
        }
      }
      document.addEventListener('submit', function (ev) {
        var form = ev.target;
        if (!rtOn || !form.matches || !form.matches('form[data-poc-form]') || ev.defaultPrevented) return;
        ev.preventDefault();                                   // a POC has no server: never reload the page
        var e = form.getAttribute('data-poc-form'), sub = ev.submitter || null;
        if (!rtRecords[e]) return;
        if (sub && pocActionHandlers[sub.getAttribute('data-poc-action')]) return;   // the logic script owns this task
        var rec = rtSave(form, form, e, sub);
        if (!rec) return;
        var modal = form.closest('.modal');
        if (modal) {
          if (window.bootstrap && window.bootstrap.Modal) window.bootstrap.Modal.getOrCreateInstance(modal).hide();
          rtPrepareForm(form, e, null);
        } else rtAfterPageSave(form, e, rec);
      });
      document.addEventListener('click', function (ev) {
        var cancel = rtOn && ev.target.closest && ev.target.closest('form[data-poc-form] [data-poc-cancel]');
        if (!cancel) return;
        var form = cancel.closest('form'), e = form.getAttribute('data-poc-form');
        rtPrepareForm(form, e, null);
        var list = rtListView(e, form.closest('.page-view'));
        if (list && window.pocNavigate) window.pocNavigate(list.getAttribute('data-view'));
      });
      // A modal form opened by an edit action of a row / detail is pre-filled with that record; by anything else
      // it opens empty.
      document.addEventListener('show.bs.modal', function (ev) {
        var form = rtOn && ev.target.querySelector && ev.target.querySelector('form[data-poc-form]');
        if (!form) return;
        var e = form.getAttribute('data-poc-form'), trigger = ev.relatedTarget, rec = null;
        if (trigger && trigger.getAttribute && trigger.getAttribute('data-poc-kind') === 'edit') {
          var host = trigger.closest('[data-id]');
          rec = host ? pocStore.get(e, host.getAttribute('data-id')) : null;
        }
        rtPrepareForm(form, e, rec);
      });

      // ---------------------------------------------------------------- wizards
      // Called by the wizard kit on Finish when the script set no onFinish: create the record from every step.
      function rtWizardFinish(host) {
        var e = rtOn && host.getAttribute('data-poc-entity');
        if (!e || !rtRecords[e]) return false;
        var finish = host.querySelector('[data-wizard="finish"]');
        if (finish && pocActionHandlers[finish.getAttribute('data-poc-action')]) return true;   // script owns it
        var rec = pocStore.add(e, rtFormValues(host));
        if (!rec) return false;
        toast((rtMeta(e) || {}).name + ' ' + rtKeyText(e, rec) + ' created');
        if (window.pocWizard) window.pocWizard.reset(host);
        var list = rtListView(e, host.closest('.page-view'));
        if (list && window.pocNavigate) window.pocNavigate(list.getAttribute('data-view'));
        return true;
      }
      document.addEventListener('poc:wizardstep', function (ev) {
        var host = rtOn && ev.target.closest && ev.target.closest('.wizard[data-poc-entity]');
        if (!host || !host.id) return;
        var review = document.querySelector('[data-poc-review="#' + host.id + '"]'), e = host.getAttribute('data-poc-entity');
        if (!review) return;
        var values = rtFormValues(host);
        review.innerHTML = Object.keys(values).map(function (k) {
          var f = rtField(e, k), shown = values[k] === '' || values[k] == null ? '<span class="text-muted">–</span>' : rtEsc(rtDisplay(f, rtRaw(values[k])));
          return '<dt>' + rtEsc(f ? f.name : k) + '</dt><dd>' + shown + '</dd>';
        }).join('');
      });

      // ---------------------------------------------------------------- list + detail, catalogs, first paint
      document.addEventListener('poc:select', function (ev) {
        var split = rtOn && ev.target.closest && ev.target.closest('.split');
        var aside = split && split.querySelector('[data-poc-detail-for][data-poc-entity]');
        if (!aside) return;
        var e = aside.getAttribute('data-poc-entity'), rec = pocStore.get(e, ev.detail && ev.detail.id);
        if (rec) rtFillDetail(aside, e, rec);
      });
      // Catalogs live in the CRUD engine; mirror their changes so KPIs and charts over them stay right.
      document.addEventListener('poc:crudchange', function (ev) {
        var e = ev.detail && ev.detail.entity;
        if (!rtOn || !e || !rtRecords[e] || !window.pocCrud) return;
        rtRecords[e] = window.pocCrud.records(e).map(function (r) {
          var o = { id: r._id };
          for (var k in r) if (k !== '_id') o[k] = r[k];
          return o;
        });
        rtLive();
        var change = { entity: e, id: null, action: 'reload', record: null };
        rtListeners.slice().forEach(function (fn) { try { fn(change); } catch (err) { console.error(err); } });
        document.dispatchEvent(new CustomEvent('poc:storechange', { detail: change }));
      });
      if (rtOn) {
        rtAll$(document, '.calendar[data-poc-entity]').forEach(function (cal) { rtCalendar(cal, cal.getAttribute('data-poc-entity')); });
        rtAll$(document, '.library[data-poc-entity]').forEach(rtLibraryFilter);
      }
