      // ---- Facet tree: window.pocTree(target, nodes, opts) ----
      // The hierarchical filter of the library screen (org unit → sub-units, category → sub-category).
      // Checking a node checks its whole branch; a parent whose branch is only partly checked shows the
      // indeterminate state — it filters by branch, the way readers think of an org chart. Hand-writing
      // this per demo is where it breaks (stale parents, lost expand state), so the shell owns it.
      //   nodes = [{ id?, label, count?, children?: [...] }]   (id defaults to label)
      //   opts  = { expanded?: depth opened on draw (default 1), selected?: [ids], onChange?(ids) }
      // pocTree.selected(t)      → every checked id, descendants included: filter records with
      //                            ids.length === 0 || ids.indexOf(rec.orgUnit) >= 0.
      // pocTree.selectedNodes(t) → the TOPMOST checked nodes [{ id, label }] — one chip per picked branch.
      // pocTree.set(t, ids) / pocTree.uncheck(t, id) / pocTree.clear(t) change it from code (chips,
      //                            "Clear all") and notify exactly like a click: opts.onChange(ids) + a
      //                            bubbling 'poc:treechange' event. Calling pocTree again redraws.
      // Elements carrying data-tree='[…nodes JSON…]' are drawn on load.
      function treeNodeId(n) { return String(n.id != null ? n.id : n.label); }
      function treeHost(target) { return typeof target === 'string' ? document.querySelector(target) : target; }
      function treeBoxes(host) { return Array.prototype.slice.call(host.querySelectorAll('input[type=checkbox]')); }
      function treeOwnBox(li) { return li.querySelector(':scope > .ft-row input[type=checkbox]'); }

      function treeSync(host) {
        // Bottom-up, so each parent reads children that are already settled.
        Array.prototype.slice.call(host.querySelectorAll('li')).reverse().forEach(function (li) {
          var own = treeOwnBox(li);
          var kids = Array.prototype.slice.call(li.querySelectorAll(':scope > ul > li')).map(treeOwnBox);
          if (kids.length) {
            var on = kids.filter(function (k) { return k.checked; }).length;
            var part = kids.some(function (k) { return k.indeterminate; });
            own.checked = on === kids.length;
            own.indeterminate = !own.checked && (on > 0 || part);
          }
          li.querySelector(':scope > .ft-row').classList.toggle('is-checked', own.checked);
        });
      }

      function treeNotify(host) {
        var ids = pocTree.selected(host);
        var o = host.__pocTree && host.__pocTree.opts;
        if (o && typeof o.onChange === 'function') o.onChange(ids);
        host.dispatchEvent(new CustomEvent('poc:treechange', { bubbles: true, detail: { ids: ids } }));
      }

      function treeCheckBranch(li, on) {
        li.querySelectorAll('input[type=checkbox]').forEach(function (x) { x.checked = on; x.indeterminate = false; });
      }

      function treeBuild(list, depth, open) {
        var ul = document.createElement('ul');
        ul.setAttribute('role', depth === 0 ? 'tree' : 'group');
        (list || []).forEach(function (n) {
          var kids = n.children || [];
          var li = document.createElement('li');
          li.setAttribute('role', 'treeitem');
          li.setAttribute('data-id', treeNodeId(n));
          var row = document.createElement('div');
          row.className = 'ft-row';
          if (kids.length) {
            li.setAttribute('aria-expanded', depth < open ? 'true' : 'false');
            var tg = document.createElement('button');
            tg.type = 'button';
            tg.className = 'ft-toggle';
            tg.setAttribute('aria-label', 'Expand or collapse ' + n.label);
            tg.innerHTML = '<i class="bi bi-chevron-right" aria-hidden="true"></i>';
            row.appendChild(tg);
          } else {
            var sp = document.createElement('span');
            sp.className = 'ft-spacer';
            row.appendChild(sp);
          }
          var lab = document.createElement('label');
          var cb = document.createElement('input');
          cb.type = 'checkbox';
          cb.className = 'form-check-input';
          cb.value = treeNodeId(n);
          var tx = document.createElement('span');
          tx.className = 'ft-label';
          tx.textContent = n.label;
          lab.appendChild(cb);
          lab.appendChild(tx);
          row.appendChild(lab);
          if (n.count != null) {
            var c = document.createElement('span');
            c.className = 'ft-count';
            c.textContent = n.count;
            row.appendChild(c);
          }
          li.appendChild(row);
          if (kids.length) li.appendChild(treeBuild(kids, depth + 1, open));
          ul.appendChild(li);
        });
        return ul;
      }

      function treeApply(host, ids) {
        var want = (ids || []).map(String);
        treeBoxes(host).forEach(function (x) { x.checked = false; x.indeterminate = false; });
        host.querySelectorAll('li').forEach(function (li) {
          if (want.indexOf(li.getAttribute('data-id')) >= 0) treeCheckBranch(li, true);
        });
        treeSync(host);
      }

      function pocTree(target, nodes, opts) {
        var host = treeHost(target);
        if (!host) { console.warn('pocTree: target not found', target); return null; }
        opts = opts || {};
        host.classList.add('facet-tree');
        host.__pocTree = { nodes: nodes || [], opts: opts };
        host.innerHTML = '';
        host.appendChild(treeBuild(host.__pocTree.nodes, 0, opts.expanded == null ? 1 : opts.expanded));
        if (!host.__pocTreeWired) {
          host.__pocTreeWired = true;
          host.addEventListener('click', function (e) {
            var tg = e.target.closest('.ft-toggle');
            if (!tg || !host.contains(tg)) return;
            var li = tg.closest('li');
            li.setAttribute('aria-expanded', li.getAttribute('aria-expanded') === 'true' ? 'false' : 'true');
          });
          host.addEventListener('change', function (e) {
            var cb = e.target;
            if (!cb.matches || !cb.matches('input[type=checkbox]') || !host.contains(cb)) return;
            treeCheckBranch(cb.closest('li'), cb.checked);
            treeSync(host);
            treeNotify(host);
          });
        }
        treeApply(host, opts.selected);
        return host;
      }
      pocTree.selected = function (target) {
        var host = treeHost(target);
        return host ? treeBoxes(host).filter(function (x) { return x.checked; }).map(function (x) { return x.value; }) : [];
      };
      pocTree.selectedNodes = function (target) {
        var host = treeHost(target), out = [];
        if (!host) return out;
        host.querySelectorAll('li').forEach(function (li) {
          var parent = li.parentElement && li.parentElement.closest('li');
          if (treeOwnBox(li).checked && !(parent && treeOwnBox(parent).checked))
            out.push({ id: li.getAttribute('data-id'), label: li.querySelector(':scope > .ft-row .ft-label').textContent });
        });
        return out;
      };
      pocTree.set = function (target, ids) {
        var host = treeHost(target);
        if (!host) return;
        treeApply(host, ids);
        treeNotify(host);
      };
      pocTree.uncheck = function (target, id) {
        var host = treeHost(target);
        if (!host) return;
        host.querySelectorAll('li').forEach(function (li) { if (li.getAttribute('data-id') === String(id)) treeCheckBranch(li, false); });
        treeSync(host);
        treeNotify(host);
      };
      pocTree.clear = function (target) { pocTree.set(target, []); };
      window.pocTree = pocTree;
      document.querySelectorAll('[data-tree]').forEach(function (h) {
        try { pocTree(h, JSON.parse(h.getAttribute('data-tree'))); }
        catch (err) { console.warn('pocTree: invalid data-tree JSON', err); }
      });

      function pocEl(target) { return typeof target === 'string' ? document.querySelector(target) : target; }

