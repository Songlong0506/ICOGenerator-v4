      // ---- Hierarchy (org chart): window.pocOrgChart(target, opts) ----
      // The `tree` screen pattern / `tree` block: records that hang under a parent record of the same object
      // (units of an organization, positions and who they report to, categories). The reader asks "who sits
      // under whom, how deep, how many" — a table cannot show that.
      //   opts = { nodes: [{ id, parent: id | null, title, key?, sub?: [text], state?, tone? }], open?: depth,
      //            source?: { entity, parent, title, key, status, sub: [fieldKey] }, onOpen?(node) }
      // A node whose parent is empty or unknown is a root; a parent loop never hangs the chart (the loop's first
      // node becomes a root). Nodes deeper than opts.open (default 2) start collapsed. The toolbar switches
      // between the chart (boxes with connector lines, scrolls sideways) and the outline (an indented list that
      // fits any width — the default on a host narrower than 640px), expands or collapses all, and counts.
      // Clicking a node selects it (kit-viz.js: the selection bar under the chart shows the record with its row
      // actions); Enter / double click opens it; ArrowRight / ArrowLeft expand or collapse. With a source the
      // chart redraws itself from pocStore when a record of that entity changes.
      // Elements carrying data-org-chart='{…opts JSON…}' are drawn on load.
      function orgDraw(host) {
        var o = host.__vizOpts, nodes = o.nodes || [], byId = {}, kids = {}, roots = [], seen = {};
        nodes.forEach(function (n) { byId[String(n.id)] = n; });
        nodes.forEach(function (n) {
          var p = n.parent != null ? String(n.parent) : '';
          if (p && byId[p] && p !== String(n.id)) (kids[p] = kids[p] || []).push(n);
          else roots.push(n);
        });
        if (!host.__orgCollapsed) {
          host.__orgCollapsed = {};
          var depthOpen = o.open == null ? 2 : o.open;
          (function mark(list, depth, path) {
            list.forEach(function (n) {
              var id = String(n.id);
              if (path[id]) return;
              if ((kids[id] || []).length && depth >= depthOpen - 1) host.__orgCollapsed[id] = true;
              var next = Object.create(path); next[id] = true;
              mark(kids[id] || [], depth + 1, next);
            });
          })(roots, 0, {});
        }
        if (host.__orgOutline == null) host.__orgOutline = host.clientWidth > 0 && host.clientWidth < 640;
        function li(n, depth) {
          var id = String(n.id);
          if (seen[id]) return '';
          seen[id] = true;
          var children = kids[id] || [], closed = !!host.__orgCollapsed[id] && children.length > 0;
          var html = '<li class="org-li' + (closed ? ' is-collapsed' : '') + '" role="none">'
            + '<div class="org-node' + (n.tone ? ' tone-' + n.tone : '') + '" data-viz-item="' + vizEsc(id) + '" data-state="' + vizEsc(n.state || '')
            + '" role="treeitem" tabindex="0" aria-level="' + (depth + 1) + '" aria-selected="false"'
            + (children.length ? ' aria-expanded="' + (closed ? 'false' : 'true') + '"' : '') + '>'
            + '<div class="org-node-head"><span class="org-title">' + vizEsc(n.title) + '</span>'
            + (n.state ? '<span class="badge text-bg-' + vizEsc(n.tone || 'secondary') + '">' + vizEsc(n.state) + '</span>' : '') + '</div>'
            + (n.key ? '<div class="org-key">' + vizEsc(n.key) + '</div>' : '')
            + (n.sub || []).map(function (s) { return '<div class="org-sub">' + vizEsc(s) + '</div>'; }).join('')
            + (children.length
              ? '<button type="button" class="org-toggle" data-org-toggle="' + vizEsc(id) + '" data-no-toast tabindex="-1" aria-label="'
                + (closed ? 'Expand' : 'Collapse') + '"><i class="bi bi-chevron-' + (closed ? 'down' : 'up') + '" aria-hidden="true"></i>'
                + '<span>' + children.length + '</span></button>'
              : '')
            + '</div>';
          var inner = children.map(function (c) { return li(c, depth + 1); }).join('');
          if (inner) html += '<ul class="org-tree" role="group">' + inner + '</ul>';
          return html + '</li>';
        }
        var body = roots.map(function (r) { return li(r, 0); }).join('');
        // Nodes left unseen sit on a parent loop with no way in from a root: show each loop from its first node.
        nodes.forEach(function (n) { if (!seen[String(n.id)]) body += li(n, 0); });
        host.classList.toggle('is-outline', !!host.__orgOutline);
        host.innerHTML = '<div class="viz-toolbar">'
          + '<div class="btn-group btn-group-sm" role="group" aria-label="View">'
          + '<button type="button" class="btn btn-outline-secondary' + (host.__orgOutline ? '' : ' active') + '" data-org-view="chart" data-no-toast aria-pressed="' + !host.__orgOutline + '"><i class="bi bi-diagram-3" aria-hidden="true"></i> Chart</button>'
          + '<button type="button" class="btn btn-outline-secondary' + (host.__orgOutline ? ' active' : '') + '" data-org-view="outline" data-no-toast aria-pressed="' + !!host.__orgOutline + '"><i class="bi bi-list-nested" aria-hidden="true"></i> Outline</button>'
          + '</div>'
          + '<button type="button" class="btn btn-link btn-sm" data-org-all="open" data-no-toast>Expand all</button>'
          + '<button type="button" class="btn btn-link btn-sm" data-org-all="close" data-no-toast>Collapse all</button>'
          + '<span class="viz-count">' + nodes.length + ' ' + (nodes.length === 1 ? 'item' : 'items') + '</span></div>'
          + (nodes.length
            ? '<div class="org-canvas"><ul class="org-tree org-root" role="tree" aria-label="' + vizEsc(host.getAttribute('data-poc-object') || 'Hierarchy') + '">' + body + '</ul></div>'
            : vizEmpty('diagram-3', 'Nothing to show yet'));
        vizWire(host, function (id) { return byId[id] || null; });
      }
      function pocOrgChart(target, opts) {
        var host = pocEl(target);
        if (!host) return;
        var prev = host.__vizOpts || {};
        host.__vizOpts = {};
        for (var k in prev) host.__vizOpts[k] = prev[k];
        for (var j in (opts || {})) host.__vizOpts[j] = opts[j];
        if (!host.__orgWired) {
          host.__orgWired = true;
          host.addEventListener('click', function (ev) {
            var t = ev.target.closest('[data-org-toggle], [data-org-view], [data-org-all]');
            if (!t || !host.contains(t)) return;
            ev.stopPropagation();
            if (t.hasAttribute('data-org-toggle')) {
              var id = t.getAttribute('data-org-toggle');
              host.__orgCollapsed[id] = !host.__orgCollapsed[id];
            } else if (t.hasAttribute('data-org-view')) {
              host.__orgOutline = t.getAttribute('data-org-view') === 'outline';
            } else {
              var close = t.getAttribute('data-org-all') === 'close';
              host.__orgCollapsed = {};
              if (close) (host.__vizOpts.nodes || []).forEach(function (n) {
                if ((host.__vizOpts.nodes || []).some(function (c) { return String(c.parent) === String(n.id); })) host.__orgCollapsed[String(n.id)] = true;
              });
            }
            orgDraw(host);
          });
          host.addEventListener('keydown', function (ev) {
            var node = ev.target.closest && ev.target.closest('.org-node');
            if (!node || (ev.key !== 'ArrowRight' && ev.key !== 'ArrowLeft')) return;
            var id = node.getAttribute('data-viz-item'), has = node.hasAttribute('aria-expanded');
            if (!has) return;
            ev.preventDefault();
            host.__orgCollapsed[id] = ev.key === 'ArrowLeft';
            orgDraw(host);
            var again = host.querySelector('.org-node[data-viz-item="' + id.replace(/"/g, '\\"') + '"]');
            if (again) again.focus();
          });
        }
        orgDraw(host);
      }
      window.pocOrgChart = pocOrgChart;
      vizLive('.org-chart[data-org-chart]', function (host, store) {
        var o = host.__vizOpts || {}, src = o.source;
        if (!src || !src.entity) return;
        var e = src.entity, recs = store.records(e), meta = store.meta(e);
        pocOrgChart(host, {
          nodes: recs.map(function (r) {
            var it = vizItem(store, e, src, r);
            it.parent = src.parent ? vizResolve(recs, meta, vizText(r[src.parent])) : null;
            return it;
          })
        });
      });
      document.querySelectorAll('[data-org-chart]').forEach(function (h) { pocOrgChart(h, vizSpec(h, 'data-org-chart')); });
