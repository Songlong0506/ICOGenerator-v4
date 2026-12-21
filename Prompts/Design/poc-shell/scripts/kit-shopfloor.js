      // ---- Shop-floor kit: work station + wall display (blocks "station" and "display") ----
      // Runs after runtime.js in the same scope (pocStore, rtRecords, rtMeta, rtCell, rtApplyWhen…). Both blocks carry
      // data-shopfloor = { tones: { state: tone }, title, since, facts: [{ key, label }] } written by the renderer
      // (PocShopfloor.Config), so nothing here guesses which field is the line name or the "stopped since" time:
      //   - station: the picker shows one .station-card[data-id] (the record of this tablet); a store change repaints that
      //     card's state band, andon colour, facts and the buttons tied to a state (data-when) — the action buttons
      //     themselves are the runtime's, so a status change from a big button moves the record like anywhere else;
      //   - display: tiles repaint on every change (new records get a tile), red tiles pulse (CSS), "Full screen" turns
      //     the page into an unattended TV (body.poc-tv-mode + the browser's fullscreen when allowed; Esc leaves);
      //   - both: the time spent in the current state ("12 min", "3 h 05 min") ticks every 30 s.
      function sfSpec(el) {
        if (!el.__sfSpec) { try { el.__sfSpec = JSON.parse(el.getAttribute('data-shopfloor') || '{}'); } catch (err) { el.__sfSpec = {}; } }
        return el.__sfSpec;
      }
      function sfTone(el, state) {
        var tones = sfSpec(el).tones || {};
        for (var k in tones) if (rtSame(k, state)) return tones[k];
        return 'secondary';
      }
      function sfSetTone(node, tone) {
        ['success', 'danger', 'warning', 'info', 'secondary'].forEach(function (t) { node.classList.remove('tone-' + t); });
        node.classList.add('tone-' + tone);
      }
      // "12 min", "3 h 05 min", "2 d 4 h" since a timestamp; '' when there is none.
      function sfElapsed(raw) {
        var s = String(raw || ''), d = new Date(s.length === 10 ? s + 'T00:00' : s.replace(' ', 'T'));
        if (!s || isNaN(d.getTime())) return '';
        var min = Math.max(0, Math.floor((Date.now() - d.getTime()) / 60000));
        if (min < 60) return min + ' min';
        if (min < 1440) { var m = min % 60; return Math.floor(min / 60) + ' h ' + (m < 10 ? '0' : '') + m + ' min'; }
        return Math.floor(min / 1440) + ' d ' + Math.floor((min % 1440) / 60) + ' h';
      }
      function sfTick(root) {
        rtAll$(root || document, '[data-since]').forEach(function (el) {
          var text = sfElapsed(el.getAttribute('data-since'));
          if (el.textContent !== text) el.textContent = text;
        });
        rtAll$(root || document, '[data-tv-clock]').forEach(function (el) {
          try { el.textContent = new Date().toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' }); } catch (err) { }
        });
      }
      function sfName(host, e, rec) {
        var s = sfSpec(host);
        return (s.title ? rtRaw(rec[s.title]) : '') || rtKeyText(e, rec);
      }
      function sfPaint(host, node, e, rec) {
        var s = sfSpec(host), state = rtState(e, rec);
        if (state) node.setAttribute('data-state', state); else node.removeAttribute('data-state');
        sfSetTone(node, sfTone(host, state));
        rtAll$(node, '[data-station-state]').forEach(function (el) { el.textContent = state || '–'; });
        rtAll$(node, '[data-since]').forEach(function (el) { el.setAttribute('data-since', s.since ? rtRaw(rec[s.since]) : ''); });
        rtAll$(node, 'dd[data-field]').forEach(function (dd) { dd.innerHTML = rtCell(e, dd.getAttribute('data-field'), rec); });
        rtAll$(node, '.tv-fact-value[data-field]').forEach(function (v) { v.textContent = pocStore.text(e, rec, v.getAttribute('data-field')); });
        if (node.classList.contains('station-card')) rtApplyWhen(node, state);
      }
      function sfNewTile(board, e, rec) {
        var s = sfSpec(board), tile = document.createElement('div');
        tile.className = 'tv-tile';
        tile.setAttribute('data-id', rec.id);
        tile.innerHTML = '<div class="tv-name">' + rtEsc(sfName(board, e, rec)) + '</div><div class="tv-state" data-station-state></div>'
          + (s.facts || []).map(function (f) {
            return '<div class="tv-fact"><span class="tv-fact-label">' + rtEsc(f.label) + '</span><span class="tv-fact-value" data-field="' + rtEsc(f.key) + '"></span></div>';
          }).join('')
          + (s.since ? '<div class="tv-since" data-since=""></div>' : '');
        var group = board.getAttribute('data-group'), want = group ? rtRaw(rec[group]) : '';
        var grids = rtAll$(board, '.tv-group'), target = null;
        grids.forEach(function (g) {
          var head = g.querySelector('.tv-group-head');
          if (!target && (!group || (head && rtSame(head.textContent, want)))) target = g.querySelector('.tv-grid');
        });
        if (!target) {
          var g = document.createElement('div');
          g.className = 'tv-group';
          g.innerHTML = (group ? '<h3 class="tv-group-head">' + rtEsc(want) + '</h3>' : '') + '<div class="tv-grid"></div>';
          board.appendChild(g);
          target = g.querySelector('.tv-grid');
        }
        var empty = board.querySelector('.empty-state');
        if (empty) empty.remove();
        target.appendChild(tile);
        return tile;
      }
      function sfSync(e, id, action) {
        rtAll$(document, '.station[data-shopfloor], .tv-board[data-shopfloor]').forEach(function (host) {
          if (host.getAttribute('data-poc-entity') !== e) return;
          var tv = host.classList.contains('tv-board'), sel = tv ? '.tv-tile[data-id]' : '.station-card[data-id]';
          var ids = id ? [id] : (rtRecords[e] || []).map(function (r) { return r.id; });
          ids.forEach(function (one) {
            var node = rtById(host, sel, one), rec = pocStore.get(e, one);
            if (action === 'remove' || !rec) { if (node && id) node.remove(); return; }
            if (!node && tv) node = sfNewTile(host, e, rec);
            if (node) { sfPaint(host, node, e, rec); if (id) rtFlash(node); }
          });
        });
        sfTick(document);
      }
      function sfPick(station, id) {
        rtAll$(station, '.station-card[data-id]').forEach(function (card) { card.hidden = card.getAttribute('data-id') !== String(id); });
      }
      function sfTv(on) {
        document.body.classList.toggle('poc-tv-mode', on);
        rtAll$(document, '[data-tv-full]').forEach(function (b) {
          b.innerHTML = on ? '<i class="bi bi-fullscreen-exit me-1" aria-hidden="true"></i>Exit full screen' : '<i class="bi bi-arrows-fullscreen me-1" aria-hidden="true"></i>Full screen';
        });
        try {
          if (on && document.documentElement.requestFullscreen && !document.fullscreenElement) document.documentElement.requestFullscreen().catch(function () { });
          if (!on && document.fullscreenElement && document.exitFullscreen) document.exitFullscreen().catch(function () { });
        } catch (err) { }
      }

      document.addEventListener('change', function (ev) {
        var pick = ev.target && ev.target.closest ? ev.target.closest('.station [data-station-pick]') : null;
        if (pick) sfPick(pick.closest('.station'), pick.value);
      });
      document.addEventListener('click', function (ev) {
        var full = ev.target && ev.target.closest ? ev.target.closest('[data-tv-full]') : null;
        if (full) sfTv(!document.body.classList.contains('poc-tv-mode'));
      });
      document.addEventListener('keydown', function (ev) {
        if (ev.key === 'Escape' && document.body.classList.contains('poc-tv-mode')) sfTv(false);
      });
      document.addEventListener('fullscreenchange', function () {
        if (!document.fullscreenElement && document.body.classList.contains('poc-tv-mode')) sfTv(false);
      });
      // A role switch ends TV mode — the sidebar must come back with the role's first screen.
      document.addEventListener('poc:rolechange', function () { if (document.body.classList.contains('poc-tv-mode')) sfTv(false); });
      document.addEventListener('poc:storechange', function (ev) {
        var d = ev.detail || {};
        if (!d.entity) return;
        sfSync(d.entity, d.id, d.action);
      });

      if (rtOn) {
        sfTick(document);
        setInterval(function () { sfTick(document); }, 30000);
      }
