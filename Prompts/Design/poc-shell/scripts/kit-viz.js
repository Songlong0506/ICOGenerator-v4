      // ---- Record views drawn as a picture — shared parts (tree, timeline, graph) ----
      // These views show records as nodes or bars, so there is no table row to carry the row actions. Clicking an
      // item SELECTS it: the item is marked, and the selection bar the renderer put right after the view
      // (<div class="viz-selection" data-viz-for="<view id>" hidden>) shows the record — title, sub line — with the
      // screen's row actions for its status (buttons with data-when show only for that status) and an Open button.
      // Enter or a double click opens the record. The bar carries data-id, so the runtime's action buttons
      // (transition, edit, delete, view) act on the selected record exactly as on a table row.
      //   vizSelect(host, item | null) — item = { id, entity?, title, sub?, state? }; null clears the selection
      //   vizOpen(host, item) — opts.onOpen?(item) when given, else pocShowRecord(item.entity || entity, item.id)
      //   vizLive(selector, redraw) — redraw(host, pocStore) whenever the store changes the host's entity (or one
      //     listed in host.__vizEntities — a graph also shows linked records of other objects)
      //   vizItem(store, entity, source, record) — { id, title, key, sub[], state, tone } read from a store record
      //     with the field keys the renderer put in the view's "source"
      //   vizEmpty(icon, text) — the standard empty state
      // The selected item survives a redraw while its record exists. A view that marks more than the item (the
      // graph lights up the neighbours) sets host.__vizOnSelect(item | null).
      function vizBar(host) {
        return host && host.id ? document.querySelector('.viz-selection[data-viz-for="' + host.id + '"]') : null;
      }
      function vizEsc(v) { var d = document.createElement('div'); d.textContent = v == null ? '' : String(v); return d.innerHTML; }
      function vizSelect(host, item) {
        var bar = vizBar(host), entity = host.getAttribute('data-poc-entity') || '';
        host.__vizSelected = item ? item.id : null;
        Array.prototype.forEach.call(host.querySelectorAll('[data-viz-item]'), function (el) {
          var on = !!item && el.getAttribute('data-viz-item') === String(item.id);
          el.classList.toggle('is-selected', on);
          if (el.hasAttribute('aria-selected')) el.setAttribute('aria-selected', on ? 'true' : 'false');
        });
        if (typeof host.__vizOnSelect === 'function') host.__vizOnSelect(item);
        if (!bar) return;
        if (!item) { bar.hidden = true; bar.removeAttribute('data-id'); return; }
        var own = !item.entity || item.entity === entity;
        bar.hidden = false;
        bar.__vizItem = item;
        bar.__vizHost = host;
        if (own) bar.setAttribute('data-id', item.rid || item.id); else bar.removeAttribute('data-id');
        bar.setAttribute('data-state', item.state || '');
        bar.querySelector('.viz-sel-title').innerHTML = vizEsc(item.title)
          + (item.state ? ' <span class="badge text-bg-' + (item.tone || 'secondary') + '">' + vizEsc(item.state) + '</span>' : '');
        bar.querySelector('.viz-sel-sub').textContent = item.sub || '';
        Array.prototype.forEach.call(bar.querySelectorAll('[data-poc-action], .dropdown'), function (b) {
          var when = b.getAttribute('data-when');
          b.hidden = !own || (when != null && when.trim().toLowerCase() !== String(item.state || '').trim().toLowerCase());
        });
      }
      function vizOpen(host, item) {
        var o = host.__vizOpts || {};
        if (!item) return;
        if (typeof o.onOpen === 'function') { o.onOpen(item); return; }
        if (window.pocShowRecord) window.pocShowRecord(item.entity || host.getAttribute('data-poc-entity'), item.rid || item.id);
      }
      function vizEmpty(icon, text) {
        return '<div class="empty-state"><i class="bi bi-' + icon + '" aria-hidden="true"></i><h3>' + vizEsc(text) + '</h3></div>';
      }
      var vizLiveViews = [];
      function vizLive(selector, redraw) { vizLiveViews.push({ selector: selector, redraw: redraw }); }
      document.addEventListener('poc:storechange', function (ev) {
        var e = ev.detail && ev.detail.entity, store = window.pocStore;
        if (!e || !store) return;
        vizLiveViews.forEach(function (v) {
          Array.prototype.forEach.call(document.querySelectorAll(v.selector), function (host) {
            if (host.getAttribute('data-poc-entity') !== e && !(host.__vizEntities || []).some(function (x) { return x === e; })) return;
            try { v.redraw(host, store); } catch (err) { console.error(err); }
          });
        });
      });
      document.addEventListener('click', function (ev) {
        var t = ev.target.closest && ev.target.closest('[data-viz-open], [data-viz-clear]');
        if (!t) return;
        var bar = t.closest('.viz-selection'), host = bar && bar.__vizHost;
        if (!host) return;
        if (t.hasAttribute('data-viz-clear')) vizSelect(host, null);
        else vizOpen(host, bar.__vizItem);
      });
      // Reads a reference value the way the sample data writes it — the name or the key of the target record.
      function vizResolve(records, meta, raw) {
        var v = String(raw == null ? '' : raw).trim().toLowerCase();
        if (!v || !meta) return null;
        for (var i = 0; i < records.length; i++) {
          var r = records[i];
          var title = meta.title ? String(r[meta.title] == null ? '' : r[meta.title]).trim().toLowerCase() : '';
          var key = meta.key ? String(r[meta.key] == null ? '' : r[meta.key]).trim().toLowerCase() : '';
          if ((title && title === v) || (key && key === v)) return String(r.id);
        }
        return null;
      }
      function vizText(v) { return Array.isArray(v) ? v.join(', ') : (v == null ? '' : String(v)); }
      function vizTone(meta, state) {
        var tones = (meta && meta.tones) || {};
        for (var k in tones) if (k.toLowerCase() === String(state || '').toLowerCase()) return tones[k];
        return state ? 'secondary' : '';
      }
      function vizItem(store, e, src, rec) {
        var state = src.status ? vizText(rec[src.status]) : '';
        var title = src.title ? vizText(rec[src.title]) : '';
        var key = src.key && src.key !== src.title ? vizText(rec[src.key]) : '';
        return {
          id: String(rec.id),
          title: title || key || String(rec.id),
          key: title ? key : '',
          sub: (src.sub || []).map(function (k) { return store.text(e, rec, k); }).filter(function (v) { return v !== ''; }),
          state: state,
          tone: state ? vizTone(store.meta(e), state) : ''
        };
      }
      // Wires the items a view just drew (elements with data-viz-item): click selects, Enter / double click opens,
      // and the previous selection comes back when its item is still there. find(id) → the item's data.
      function vizWire(host, find) {
        Array.prototype.forEach.call(host.querySelectorAll('[data-viz-item]'), function (el) {
          var id = el.getAttribute('data-viz-item');
          el.addEventListener('click', function (ev) {
            var inner = ev.target.closest('button, a');
            if (inner && inner !== el) return; // a control inside the item (expand / collapse) is not a selection
            vizSelect(host, find(id));
          });
          el.addEventListener('dblclick', function () { vizOpen(host, find(id)); });
          el.addEventListener('keydown', function (ev) {
            if (ev.key === 'Enter') { ev.preventDefault(); vizSelect(host, find(id)); vizOpen(host, find(id)); }
            else if (ev.key === ' ') { ev.preventDefault(); vizSelect(host, find(id)); }
            else if (ev.key === 'Escape') vizSelect(host, null);
          });
        });
        var keep = host.__vizSelected;
        vizSelect(host, keep != null && find(keep) ? find(keep) : null);
      }
      // A view's spec arrives as JSON in a data attribute the renderer wrote; a broken one draws nothing.
      function vizSpec(host, attr) {
        try { return JSON.parse(host.getAttribute(attr) || '{}'); } catch (err) { console.error(err); return {}; }
      }
