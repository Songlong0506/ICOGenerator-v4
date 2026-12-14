      // ---- Side-by-side comparison: window.pocCompare(target, opts) ----
      // The `compare` block: 2–4 records of one object in columns, one row per field — the reader asks "which of
      // these is better / what differs" (quotes from suppliers, plans, candidates). A table row per record makes
      // the reader hold the other rows in their head.
      //   opts = { records: [{ id, title, values: { fieldKey: text } }], fields: [{ key, name, type }],
      //            picked?: [id], max?: number (default 4), source?: { entity } }
      // Each column header is a picker over all records, with Open (the record dialog) and, above two columns,
      // Remove; "Add" adds a column up to max. Rows whose values differ across the columns are marked, and the
      // "Only differences" switch hides the rest. With a source the comparison redraws itself from pocStore and
      // keeps the picked records that still exist.
      // Elements carrying data-compare='{…opts JSON…}' are drawn on load.
      function cmpDraw(host) {
        var o = host.__vizOpts, recs = o.records || [], fields = o.fields || [], max = o.max || 4, byId = {};
        recs.forEach(function (r) { byId[String(r.id)] = r; });
        var picked = (host.__cmpPicked || o.picked || []).map(String).filter(function (id) { return byId[id]; });
        recs.forEach(function (r) { if (picked.length < 2 && picked.indexOf(String(r.id)) < 0) picked.push(String(r.id)); });
        host.__cmpPicked = picked;
        var only = !!host.__cmpOnly, cols = picked.map(function (id) { return byId[id]; }), diffs = 0;
        var rows = fields.map(function (f) {
          var vals = cols.map(function (r) { return vizText((r.values || {})[f.key]); });
          var diff = vals.some(function (v) { return v.trim().toLowerCase() !== vals[0].trim().toLowerCase(); });
          if (diff) diffs++;
          return '<tr class="' + (diff ? 'is-diff' : 'is-same') + '"' + (only && !diff ? ' hidden' : '') + '><th scope="row">' + vizEsc(f.name) + '</th>'
            + vals.map(function (v) {
              return '<td' + (f.type === 'number' || f.type === 'money' ? ' class="text-end"' : '') + '>' + (v === '' ? '<span class="text-muted">–</span>' : vizEsc(v)) + '</td>';
            }).join('') + '</tr>';
        }).join('');
        var head = cols.map(function (r, i) {
          return '<th scope="col"><div class="compare-pick">'
            + '<select class="form-select form-select-sm" data-cmp-col="' + i + '" aria-label="Record in column ' + (i + 1) + '">'
            + recs.map(function (x) {
              return '<option value="' + vizEsc(x.id) + '"' + (String(x.id) === String(r.id) ? ' selected' : '') + '>' + vizEsc(x.title) + '</option>';
            }).join('') + '</select>'
            + '<div class="compare-col-actions">'
            + '<button type="button" class="btn btn-link btn-sm" data-cmp-open="' + vizEsc(r.id) + '" data-no-toast>Open</button>'
            + (cols.length > 2 ? '<button type="button" class="btn btn-link btn-sm text-danger" data-cmp-remove="' + i + '" data-no-toast>Remove</button>' : '')
            + '</div></div></th>';
        }).join('');
        host.innerHTML = '<div class="viz-toolbar">'
          + '<div class="form-check form-switch mb-0"><input class="form-check-input" type="checkbox" role="switch" id="' + vizEsc((host.id || 'cmp') + '-only')
          + '" data-cmp-only' + (only ? ' checked' : '') + '><label class="form-check-label" for="' + vizEsc((host.id || 'cmp') + '-only') + '">Only differences</label></div>'
          + (cols.length < max && recs.length > cols.length
            ? '<button type="button" class="btn btn-outline-secondary btn-sm" data-cmp-add data-no-toast><i class="bi bi-plus-lg" aria-hidden="true"></i> Add column</button>' : '')
          + '<span class="viz-count">' + diffs + ' of ' + fields.length + ' fields differ</span></div>'
          + (recs.length < 2
            ? vizEmpty('layout-three-columns', 'Add at least two records to compare')
            : '<div class="table-responsive"><table class="table compare-table align-middle"><thead><tr><th scope="col" class="compare-field">Field</th>' + head
              + '</tr></thead><tbody>' + rows + '</tbody></table></div>');
      }
      function pocCompare(target, opts) {
        var host = pocEl(target);
        if (!host) return;
        var prev = host.__vizOpts || {};
        host.__vizOpts = {};
        for (var k in prev) host.__vizOpts[k] = prev[k];
        for (var j in (opts || {})) host.__vizOpts[j] = opts[j];
        if (opts && opts.picked) host.__cmpPicked = opts.picked.map(String);
        if (!host.__cmpWired) {
          host.__cmpWired = true;
          host.addEventListener('change', function (ev) {
            var t = ev.target;
            if (t.hasAttribute('data-cmp-only')) host.__cmpOnly = t.checked;
            else if (t.hasAttribute('data-cmp-col')) host.__cmpPicked[+t.getAttribute('data-cmp-col')] = t.value;
            else return;
            cmpDraw(host);
          });
          host.addEventListener('click', function (ev) {
            var t = ev.target.closest('[data-cmp-open], [data-cmp-remove], [data-cmp-add]');
            if (!t || !host.contains(t)) return;
            if (t.hasAttribute('data-cmp-open')) {
              if (window.pocShowRecord) window.pocShowRecord((host.__vizOpts.source || {}).entity || host.getAttribute('data-poc-entity'), t.getAttribute('data-cmp-open'));
              return;
            }
            if (t.hasAttribute('data-cmp-remove')) host.__cmpPicked.splice(+t.getAttribute('data-cmp-remove'), 1);
            else {
              var next = (host.__vizOpts.records || []).filter(function (r) { return host.__cmpPicked.indexOf(String(r.id)) < 0; })[0];
              if (next) host.__cmpPicked.push(String(next.id));
            }
            cmpDraw(host);
          });
        }
        cmpDraw(host);
      }
      window.pocCompare = pocCompare;
      vizLive('.compare[data-compare]', function (host, store) {
        var o = host.__vizOpts || {}, src = o.source;
        if (!src || !src.entity) return;
        var e = src.entity, meta = store.meta(e) || {};
        pocCompare(host, {
          records: store.records(e).map(function (r) {
            var it = vizItem(store, e, { title: meta.title, key: meta.key }, r), values = {};
            (o.fields || []).forEach(function (f) { values[f.key] = store.text(e, r, f.key); });
            return { id: it.id, title: it.title, values: values };
          })
        });
      });
      document.querySelectorAll('[data-compare]').forEach(function (h) { pocCompare(h, vizSpec(h, 'data-compare')); });
