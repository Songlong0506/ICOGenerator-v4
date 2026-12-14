      // ---- Timeline (Gantt): window.pocTimeline(target, opts) ----
      // The `timeline` screen pattern / `timeline` block: records that run over a period — a start date and an
      // end date (projects, phases, campaigns, leave, contracts). The reader asks "what runs when, what overlaps,
      // what is late" — a calendar shows days, not spans across months.
      //   opts = { items: [{ id, title, key?, start: 'YYYY-MM-DD', end?: 'YYYY-MM-DD', milestone?, lane?, sub?: [text],
      //                      state?, tone? }],
      //            scale?: 'week' | 'month', source?: { entity, start, end, lane, title, key, status, sub: [fieldKey] },
      //            onOpen?(item) }
      // One row per item, grouped under its lane (when items carry one); a bar from start to end, tinted by
      // status like the badges; an item without an end is a milestone (a diamond on its day). The toolbar
      // switches Week / Month scale and jumps to today; the label column stays put while the track scrolls
      // sideways. Clicking a bar or its label selects the record (kit-viz.js selection bar with its row actions);
      // Enter / double click opens it. With a source the timeline redraws itself from pocStore.
      // Elements carrying data-timeline='{…opts JSON…}' are drawn on load.
      var TL_DAY = 86400000;
      var TL_MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
      var TL_WIDTH = { week: 32, month: 7 };
      function tlDay(s) {
        var m = /^(\d{4})-(\d{2})-(\d{2})/.exec(s || '');
        return m ? Math.round(Date.UTC(+m[1], +m[2] - 1, +m[3]) / TL_DAY) : null;
      }
      function tlDate(day) { return new Date(day * TL_DAY); }
      function tlLabel(day) { var d = tlDate(day); return d.getUTCDate() + ' ' + TL_MONTHS[d.getUTCMonth()] + ' ' + d.getUTCFullYear(); }
      function tlToday() { var n = new Date(); return Math.round(Date.UTC(n.getFullYear(), n.getMonth(), n.getDate()) / TL_DAY); }
      function tlRange(items, scale) {
        var lo = null, hi = null, today = tlToday();
        items.forEach(function (it) {
          var s = tlDay(it.start), e = tlDay(it.end) || s;
          if (s == null) return;
          if (lo == null || s < lo) lo = s;
          if (hi == null || e > hi) hi = e;
        });
        if (lo == null) { lo = today; hi = today; }
        if (today >= lo - 60 && today <= hi + 60) { lo = Math.min(lo, today); hi = Math.max(hi, today); }
        if (scale === 'month') {
          var a = tlDate(lo), b = tlDate(hi);
          lo = Math.round(Date.UTC(a.getUTCFullYear(), a.getUTCMonth(), 1) / TL_DAY);
          hi = Math.round(Date.UTC(b.getUTCFullYear(), b.getUTCMonth() + 1, 1) / TL_DAY) - 1;
        } else {
          lo -= (tlDate(lo).getUTCDay() + 6) % 7;                 // back to Monday
          hi += 6 - (tlDate(hi).getUTCDay() + 6) % 7;             // on to Sunday
        }
        return { lo: lo, hi: hi };
      }
      function tlHead(r, scale, w) {
        var html = '', d;
        if (scale === 'month') {
          for (d = r.lo; d <= r.hi;) {
            var x = tlDate(d), next = Math.round(Date.UTC(x.getUTCFullYear(), x.getUTCMonth() + 1, 1) / TL_DAY);
            html += '<div class="gantt-tick" style="width:' + ((Math.min(next, r.hi + 1) - d) * w) + 'px">'
              + TL_MONTHS[x.getUTCMonth()] + (x.getUTCMonth() === 0 || d === r.lo ? ' ' + x.getUTCFullYear() : '') + '</div>';
            d = next;
          }
        } else {
          for (d = r.lo; d <= r.hi; d += 7)
            html += '<div class="gantt-tick" style="width:' + (7 * w) + 'px">' + vizEsc(tlLabel(d).replace(/ \d{4}$/, '')) + '</div>';
        }
        return html;
      }
      function tlDraw(host) {
        var o = host.__vizOpts, scale = host.__tlScale || (o.scale === 'month' ? 'month' : 'week'), w = TL_WIDTH[scale];
        var items = (o.items || []).filter(function (it) { return tlDay(it.start) != null; });
        var r = tlRange(items, scale), width = (r.hi - r.lo + 1) * w, today = tlToday(), byId = {}, lane = null, rows = '';
        var laned = items.some(function (it) { return it.lane; });
        items.forEach(function (it) {
          var id = String(it.id), s = tlDay(it.start), e = Math.max(tlDay(it.end) || s, s), ms = !!it.milestone;
          byId[id] = it;
          if (laned && (it.lane || '') !== lane) {
            lane = it.lane || '';
            rows += '<div class="gantt-lane"><div class="gantt-label">' + vizEsc(lane || 'No group') + '</div><div class="gantt-track"></div></div>';
          }
          var when = ms ? tlLabel(s) : tlLabel(s) + ' – ' + tlLabel(e);
          rows += '<div class="gantt-row">'
            + '<div class="gantt-label" data-viz-item="' + vizEsc(id) + '" tabindex="-1"><span class="gantt-title">' + vizEsc(it.title) + '</span>'
            + (it.key ? '<span class="gantt-key">' + vizEsc(it.key) + '</span>' : '') + '</div>'
            + '<div class="gantt-track">'
            + '<button type="button" class="gantt-bar' + (ms ? ' is-milestone' : '') + ' tone-' + vizEsc(it.tone || 'primary') + '" data-viz-item="' + vizEsc(id)
            + '" data-state="' + vizEsc(it.state || '') + '" data-no-toast aria-selected="false" style="left:' + ((s - r.lo) * w) + 'px;'
            + (ms ? '' : 'width:' + Math.max((e - s + 1) * w - 2, 6) + 'px') + '" title="' + vizEsc(it.title + ' · ' + when) + '" aria-label="'
            + vizEsc(it.title + ', ' + when + (it.state ? ', ' + it.state : '')) + '">'
            + (ms ? '' : '<span class="gantt-bar-text">' + vizEsc(it.title) + '</span>') + '</button>'
            + '</div></div>';
        });
        host.innerHTML = '<div class="viz-toolbar">'
          + '<div class="btn-group btn-group-sm" role="group" aria-label="Scale">'
          + ['week', 'month'].map(function (s) {
            return '<button type="button" class="btn btn-outline-secondary' + (s === scale ? ' active' : '') + '" data-tl-scale="' + s
              + '" data-no-toast aria-pressed="' + (s === scale) + '">' + (s === 'week' ? 'Weeks' : 'Months') + '</button>';
          }).join('')
          + '</div><button type="button" class="btn btn-link btn-sm" data-tl-today data-no-toast>Today</button>'
          + '<span class="viz-count">' + items.length + ' ' + (items.length === 1 ? 'item' : 'items') + '</span></div>'
          + (items.length
            ? '<div class="gantt-scroll"><div class="gantt-inner" style="--gantt-track-w:' + width + 'px">'
              + '<div class="gantt-head"><div class="gantt-label">' + vizEsc(host.getAttribute('data-poc-object') || '') + '</div>'
              + '<div class="gantt-track">' + tlHead(r, scale, w) + '</div></div>'
              + rows
              + (today >= r.lo && today <= r.hi ? '<div class="gantt-today" style="--gantt-today-x:' + ((today - r.lo) * w + w / 2) + 'px" aria-hidden="true"></div>' : '')
              + '</div></div>'
            : vizEmpty('bar-chart-steps', 'Nothing scheduled yet'));
        host.__tlRange = r;
        vizWire(host, function (id) { return byId[id] || null; });
        if (!host.__tlScrolled && items.length) { host.__tlScrolled = true; tlScrollTo(host, today >= r.lo && today <= r.hi ? today : tlDay(items[0].start)); }
      }
      function tlScrollTo(host, day) {
        var sc = host.querySelector('.gantt-scroll'), r = host.__tlRange;
        if (!sc || !r) return;
        var w = TL_WIDTH[host.__tlScale || (host.__vizOpts.scale === 'month' ? 'month' : 'week')];
        sc.scrollLeft = Math.max(0, (day - r.lo) * w - 120); // leave a little of what came before in view
      }
      function pocTimeline(target, opts) {
        var host = pocEl(target);
        if (!host) return;
        var prev = host.__vizOpts || {};
        host.__vizOpts = {};
        for (var k in prev) host.__vizOpts[k] = prev[k];
        for (var j in (opts || {})) host.__vizOpts[j] = opts[j];
        if (!host.__tlWired) {
          host.__tlWired = true;
          host.addEventListener('click', function (ev) {
            var t = ev.target.closest('[data-tl-scale], [data-tl-today]');
            if (!t || !host.contains(t)) return;
            if (t.hasAttribute('data-tl-today')) { tlScrollTo(host, tlToday()); return; }
            host.__tlScale = t.getAttribute('data-tl-scale');
            host.__tlScrolled = false;
            tlDraw(host);
          });
        }
        tlDraw(host);
      }
      window.pocTimeline = pocTimeline;
      vizLive('.gantt[data-timeline]', function (host, store) {
        var o = host.__vizOpts || {}, src = o.source;
        if (!src || !src.entity || !src.start) return;
        var e = src.entity;
        var items = store.records(e).filter(function (r) { return tlDay(vizText(r[src.start])) != null; }).map(function (r) {
          var it = vizItem(store, e, src, r), s = vizText(r[src.start]).slice(0, 10), end = src.end ? vizText(r[src.end]).slice(0, 10) : '';
          it.start = s;
          it.end = tlDay(end) != null && end >= s ? end : s;
          it.milestone = !src.end || tlDay(end) == null;
          it.lane = src.lane ? store.text(e, r, src.lane) : '';
          return it;
        });
        items.sort(function (a, b) { return a.lane === b.lane ? (a.start < b.start ? -1 : a.start > b.start ? 1 : 0) : (a.lane < b.lane ? -1 : 1); });
        pocTimeline(host, { items: items });
      });
      document.querySelectorAll('[data-timeline]').forEach(function (h) { pocTimeline(h, vizSpec(h, 'data-timeline')); });
