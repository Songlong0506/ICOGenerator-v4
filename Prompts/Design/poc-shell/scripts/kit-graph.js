      // ---- Relationship graph: window.pocGraph(target, opts) ----
      // The `graph` screen pattern / `graph` block: records that point at each other (a task depends on tasks, a
      // service calls services, a supplier supplies parts). The reader asks "what is connected to what, what
      // depends on this one" — a table only shows one link per cell. It is for LOOKING: relations are created
      // and edited in the form of the object's home screen.
      //   opts = { nodes: [{ id, rid?, entity?, group?, label, state?, tone? }], edges: [{ from, to, label? }],
      //            source?: { entity, links: [{ key, name, entity }] }, onOpen?(node) }
      // A node's id is unique across objects ('<entity>:<record id>'); rid is the record id and entity its object,
      // so a linked record of ANOTHER object shows too (its colour says which object — see the legend) and opens
      // in its own record dialog. The layout is computed once per draw with a fixed number of force steps from
      // a fixed start, so the same data always draws the same picture. Edges are arrows from → to; selecting a
      // node lights up its neighbours and the labels of its edges. Zoom in / out / fit in the toolbar; the
      // picture scrolls when zoomed. With a source the graph redraws itself from pocStore.
      // Elements carrying data-graph='{…opts JSON…}' are drawn on load.
      var GR_H = 420, GR_NODE_H = 34, GR_STEPS = 320;
      function grWidth(label) { return Math.min(200, Math.max(84, String(label).length * 7 + 28)); }
      function grShort(label) { label = String(label == null ? '' : label); return label.length > 24 ? label.slice(0, 23) + '…' : label; }
      function grLayout(nodes, edges, W, H) {
        var n = nodes.length, pos = {}, idx = {};
        nodes.forEach(function (node, i) {
          var a = 2 * Math.PI * i / Math.max(n, 1), rad = Math.min(W, H) * 0.35;
          pos[node.id] = { x: W / 2 + rad * Math.cos(a), y: H / 2 + rad * Math.sin(a) };
          idx[node.id] = i;
        });
        if (n < 2) { if (n) pos[nodes[0].id] = { x: W / 2, y: H / 2 }; return pos; }
        var k = Math.sqrt(W * H / n) * 0.75, t = W / 8;
        for (var step = 0; step < GR_STEPS; step++) {
          var disp = {};
          nodes.forEach(function (a) { disp[a.id] = { x: 0, y: 0 }; });
          for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++) {
              var pa = pos[nodes[i].id], pb = pos[nodes[j].id], dx = pa.x - pb.x, dy = pa.y - pb.y;
              var d = Math.max(Math.sqrt(dx * dx + dy * dy), 0.01), f = k * k / d;
              disp[nodes[i].id].x += dx / d * f; disp[nodes[i].id].y += dy / d * f;
              disp[nodes[j].id].x -= dx / d * f; disp[nodes[j].id].y -= dy / d * f;
            }
          edges.forEach(function (e) {
            var pa = pos[e.from], pb = pos[e.to];
            if (!pa || !pb || e.from === e.to) return;
            var dx = pa.x - pb.x, dy = pa.y - pb.y, d = Math.max(Math.sqrt(dx * dx + dy * dy), 0.01), f = d * d / k;
            disp[e.from].x -= dx / d * f; disp[e.from].y -= dy / d * f;
            disp[e.to].x += dx / d * f; disp[e.to].y += dy / d * f;
          });
          nodes.forEach(function (a) {
            var p = pos[a.id], v = disp[a.id];
            v.x += (W / 2 - p.x) * 0.02 * k / 10; v.y += (H / 2 - p.y) * 0.02 * k / 10; // a pull to the middle keeps islands close
            var len = Math.max(Math.sqrt(v.x * v.x + v.y * v.y), 0.01), m = Math.min(len, t);
            p.x += v.x / len * m; p.y += v.y / len * m;
          });
          t = Math.max(t * 0.985, 0.5);
        }
        return pos;
      }
      // Where the line from the centre of a node box towards (tx, ty) leaves the box — arrows end at the border.
      function grEdgePoint(p, w, tx, ty) {
        var dx = tx - p.x, dy = ty - p.y, hw = w / 2 + 3, hh = GR_NODE_H / 2 + 3;
        if (!dx && !dy) return { x: p.x, y: p.y };
        var s = Math.min(dx ? hw / Math.abs(dx) : Infinity, dy ? hh / Math.abs(dy) : Infinity);
        return { x: p.x + dx * s, y: p.y + dy * s };
      }
      function grDraw(host) {
        var o = host.__vizOpts, nodes = (o.nodes || []).slice(), edges = (o.edges || []).filter(function (e) { return e.from != null && e.to != null; });
        var own = host.getAttribute('data-poc-entity'), byId = {}, groups = [], W = Math.max(host.clientWidth || 0, 640), H = Math.max(GR_H, Math.round(Math.sqrt(nodes.length) * 90));
        nodes.sort(function (a, b) { return String(a.id) < String(b.id) ? -1 : String(a.id) > String(b.id) ? 1 : 0; });
        nodes.forEach(function (n) {
          byId[String(n.id)] = n;
          var g = n.group || n.entity || '';
          if (groups.indexOf(g) < 0) groups.push(g);
        });
        edges = edges.filter(function (e) { return byId[String(e.from)] && byId[String(e.to)]; });
        var pos = grLayout(nodes, edges, W, H), minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
        nodes.forEach(function (n) {
          var p = pos[n.id], w = grWidth(grShort(n.label));
          minX = Math.min(minX, p.x - w / 2); maxX = Math.max(maxX, p.x + w / 2);
          minY = Math.min(minY, p.y - GR_NODE_H / 2); maxY = Math.max(maxY, p.y + GR_NODE_H / 2);
        });
        var pad = 24, vb = nodes.length ? [minX - pad, minY - pad, maxX - minX + 2 * pad, maxY - minY + 2 * pad] : [0, 0, W, H];
        var marker = 'gr-arrow-' + (host.id || 'g');
        var svg = '<svg class="gr-svg" viewBox="' + vb.map(function (v) { return Math.round(v); }).join(' ') + '" role="group" aria-label="'
          + vizEsc((host.getAttribute('data-poc-object') || '') + ' relationships') + '">'
          + '<defs><marker id="' + marker + '" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse">'
          + '<path d="M0,0 L10,5 L0,10 z" class="gr-arrow-head"/></marker></defs><g class="gr-edges">';
        edges.forEach(function (e) {
          var a = byId[String(e.from)], b = byId[String(e.to)], pa = pos[a.id], pb = pos[b.id];
          var s = grEdgePoint(pa, grWidth(grShort(a.label)), pb.x, pb.y), t = grEdgePoint(pb, grWidth(grShort(b.label)), pa.x, pa.y);
          svg += '<g class="gr-edge" data-gr-from="' + vizEsc(a.id) + '" data-gr-to="' + vizEsc(b.id) + '">'
            + '<line x1="' + s.x.toFixed(1) + '" y1="' + s.y.toFixed(1) + '" x2="' + t.x.toFixed(1) + '" y2="' + t.y.toFixed(1) + '" marker-end="url(#' + marker + ')"/>'
            + (e.label ? '<text class="gr-edge-label" x="' + ((s.x + t.x) / 2).toFixed(1) + '" y="' + ((s.y + t.y) / 2 - 4).toFixed(1) + '" text-anchor="middle">' + vizEsc(e.label) + '</text>' : '')
            + '</g>';
        });
        svg += '</g><g class="gr-nodes">';
        nodes.forEach(function (n) {
          var p = pos[n.id], text = grShort(n.label), w = grWidth(text), g = groups.indexOf(n.group || n.entity || '') % 8 + 1;
          var foreign = n.entity && n.entity !== own;
          svg += '<g class="gr-node gr-group-' + g + (foreign ? ' is-foreign' : '') + '" data-viz-item="' + vizEsc(n.id) + '" data-state="' + vizEsc(n.state || '')
            + '" transform="translate(' + (p.x - w / 2).toFixed(1) + ' ' + (p.y - GR_NODE_H / 2).toFixed(1) + ')" tabindex="0" role="button" aria-selected="false" aria-label="'
            + vizEsc(n.label + (n.group ? ', ' + n.group : '') + (n.state ? ', ' + n.state : '')) + '">'
            + '<title>' + vizEsc(n.label + (n.state ? ' · ' + n.state : '')) + '</title>'
            + '<rect class="gr-box" width="' + w + '" height="' + GR_NODE_H + '" rx="8"/>'
            + (n.tone ? '<circle class="gr-dot tone-' + vizEsc(n.tone) + '" cx="14" cy="' + GR_NODE_H / 2 + '" r="4"/>' : '')
            + '<text class="gr-label" x="' + (n.tone ? 24 : w / 2) + '" y="' + (GR_NODE_H / 2 + 4) + '"' + (n.tone ? '' : ' text-anchor="middle"') + '>' + vizEsc(text) + '</text>'
            + '</g>';
        });
        svg += '</g></svg>';
        var legend = groups.length > 1
          ? '<div class="gr-legend">' + groups.map(function (g, i) {
            return '<span class="gr-legend-item"><span class="gr-swatch gr-group-' + (i % 8 + 1) + '" aria-hidden="true"></span>' + vizEsc(g) + '</span>';
          }).join('') + '</div>'
          : '';
        var zoom = host.__grZoom || 1;
        host.innerHTML = '<div class="viz-toolbar">'
          + '<div class="btn-group btn-group-sm" role="group" aria-label="Zoom">'
          + '<button type="button" class="btn btn-outline-secondary" data-gr-zoom="out" data-no-toast aria-label="Zoom out"><i class="bi bi-dash-lg" aria-hidden="true"></i></button>'
          + '<button type="button" class="btn btn-outline-secondary" data-gr-zoom="fit" data-no-toast>Fit</button>'
          + '<button type="button" class="btn btn-outline-secondary" data-gr-zoom="in" data-no-toast aria-label="Zoom in"><i class="bi bi-plus-lg" aria-hidden="true"></i></button>'
          + '</div>' + legend
          + '<span class="viz-count">' + nodes.length + ' ' + (nodes.length === 1 ? 'item' : 'items') + ' · ' + edges.length + ' ' + (edges.length === 1 ? 'link' : 'links') + '</span></div>'
          + (nodes.length
            ? '<div class="gr-canvas"><div class="gr-stage" style="--gr-zoom:' + zoom + '">' + svg + '</div></div>'
            : vizEmpty('share', 'No relationships yet'));
        host.__vizOnSelect = function (item) {
          var svgEl = host.querySelector('.gr-svg');
          if (!svgEl) return;
          var hot = {};
          if (item) {
            hot[item.id] = true;
            edges.forEach(function (e) {
              if (String(e.from) === String(item.id)) hot[String(e.to)] = true;
              if (String(e.to) === String(item.id)) hot[String(e.from)] = true;
            });
          }
          svgEl.classList.toggle('is-focused', !!item);
          Array.prototype.forEach.call(svgEl.querySelectorAll('.gr-node'), function (g) { g.classList.toggle('is-hot', !!hot[g.getAttribute('data-viz-item')]); });
          Array.prototype.forEach.call(svgEl.querySelectorAll('.gr-edge'), function (g) {
            g.classList.toggle('is-hot', !!item && (g.getAttribute('data-gr-from') === String(item.id) || g.getAttribute('data-gr-to') === String(item.id)));
          });
        };
        vizWire(host, function (id) {
          var n = byId[id];
          if (!n) return null;
          return { id: String(n.id), rid: n.rid != null ? String(n.rid) : String(n.id), entity: n.entity, title: n.label,
            sub: n.group && n.entity !== own ? n.group : '', state: n.state, tone: n.tone };
        });
      }
      function pocGraph(target, opts) {
        var host = pocEl(target);
        if (!host) return;
        var prev = host.__vizOpts || {};
        host.__vizOpts = {};
        for (var k in prev) host.__vizOpts[k] = prev[k];
        for (var j in (opts || {})) host.__vizOpts[j] = opts[j];
        var src = host.__vizOpts.source;
        host.__vizEntities = src && src.links ? src.links.map(function (l) { return l.entity; }).filter(Boolean) : [];
        if (!host.__grWired) {
          host.__grWired = true;
          host.addEventListener('click', function (ev) {
            var t = ev.target.closest('[data-gr-zoom]');
            if (t && host.contains(t)) {
              var how = t.getAttribute('data-gr-zoom'), z = host.__grZoom || 1;
              host.__grZoom = how === 'fit' ? 1 : Math.max(1, Math.min(3, how === 'in' ? z * 1.25 : z / 1.25));
              var stage = host.querySelector('.gr-stage');
              if (stage) stage.style.setProperty('--gr-zoom', String(host.__grZoom));
              return;
            }
            // A click on the empty canvas clears the selection, like Escape.
            if (ev.target.closest('.gr-canvas') && !ev.target.closest('.gr-node')) vizSelect(host, null);
          });
        }
        grDraw(host);
      }
      window.pocGraph = pocGraph;
      vizLive('.rel-graph[data-graph]', function (host, store) {
        var o = host.__vizOpts || {}, src = o.source;
        if (!src || !src.entity) return;
        var e = src.entity, nodes = [], edges = [], known = {};
        function node(ent, rec) {
          var meta = store.meta(ent) || {}, it = vizItem(store, ent, { title: meta.title, key: meta.key, status: ent === e ? meta.status : null }, rec);
          var id = ent + ':' + it.id;
          if (!known[id]) { known[id] = true; nodes.push({ id: id, rid: it.id, entity: ent, group: meta.name || ent, label: it.title, state: it.state, tone: it.tone }); }
          return id;
        }
        var recs = store.records(e);
        recs.forEach(function (r) { node(e, r); });
        recs.forEach(function (r) {
          (src.links || []).forEach(function (l) {
            if (!l.entity) return;
            var targets = store.records(l.entity), meta = store.meta(l.entity);
            var raw = r[l.key], values = Array.isArray(raw) ? raw : [raw];
            values.forEach(function (v) {
              var tid = vizResolve(targets, meta, vizText(v));
              if (tid == null) return;
              var trec = null;
              for (var i = 0; i < targets.length; i++) if (String(targets[i].id) === tid) trec = targets[i];
              edges.push({ from: e + ':' + r.id, to: node(l.entity, trec), label: l.name });
            });
          });
        });
        pocGraph(host, { nodes: nodes, edges: edges });
      });
      document.querySelectorAll('[data-graph]').forEach(function (h) { pocGraph(h, vizSpec(h, 'data-graph')); });
