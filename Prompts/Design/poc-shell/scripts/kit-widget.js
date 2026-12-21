      // ---- Hand-built widgets, run isolated (block type "widget") ----
      // A widget is the one part of a POC that is drawn by code the POC agent wrote: whatever shape a screen needs that
      // no standard block has — the card grid of a marketplace, a chat thread, a floor plan, a seat map, a route map,
      // a simulation. Its code never runs in this page. Each widget gets its own
      // frame: <iframe sandbox="allow-scripts"> (an opaque origin — it cannot read this page, its cookies or its
      // storage) whose document carries a Content-Security-Policy that blocks every network request. Into it go only
      // the design tokens (the :root custom properties of this page, resolved), the widget's own CSS and its code;
      // the sample records of the objects the widget declared arrive by postMessage, again whenever the store changes
      // them. The widget talks back by message only — select or open a record, report that it drew or failed.
      //
      // The renderer writes <div class="poc-widget" id data-widget='{ title, height, fit, main, entities, script, style }'>
      // (data-poc-entity = the main object, followed by the selection bar of kit-viz.js when there is one). fit: the
      // widget is the main content of its screen — the frame grows with what it drew (height is the minimum), the
      // page scrolls, not the frame; without it the frame keeps its height (a drawing sized to the frame). The code is
      // the BODY of function (root, api): called on load and again whenever the data or the frame's size changes
      // (root is emptied first). The api — and nothing else — is what a widget can use:
      //   api.objects() → names of the objects it may read
      //   api.records(object) → copies of the sample records (field keys in camelCase, plus id)
      //   api.get(object, id) → one record or null
      //   api.meta(object) → { name, title, key, status, states, fields: [{ key, name, type, reference }] }
      //   api.text(object, record, fieldKey) → the value as the rest of the POC shows it (number format, money, Yes/No)
      //   api.tone(object, record) → { name, color, bg, fg } of the record's status (token values)
      //   api.token('--color-primary') → the resolved value of a design token (for canvas or SVG attributes)
      //   api.el(tag, attrs?, parent?) / api.svg(tag, attrs?, parent?) → a new element (attrs: class, text, style
      //     object, data-*, aria-*, on<event> functions), appended to parent when given
      //   api.size() → { width, height } of the frame
      //   api.select(object, id) / api.select(null) — select a record (the bar under the widget shows it with the
      //     screen's row actions); api.selected() → { object, id } | null; api.open(object, id) — the record dialog
      //   api.actions(id) → [{ task, label }] the screen's row actions open to that record of the main object (the
      //     ones its status allows); api.action(taskOrLabel, id) — runs one of them: the record is selected and the
      //     matching button of the selection bar is pressed, so the action goes through the runtime of every other
      //     block (transition, confirm dialog, edit form, the page script's pocAction). A widget writes no data itself.
      //   api.state — an object kept between draws (zoom, a toggle…); api.onCleanup(fn) — runs before the next draw
      //   api.empty(text) — the standard empty message
      // State on the host for the runtime check and the reviewer: data-widget-state = loading | ready | error,
      // data-widget-error, data-widget-nodes (elements the last draw made); a failure also shows .widget-error.
      var widgetTokenCss = null;
      function widgetTokens() {
        if (widgetTokenCss != null) return widgetTokenCss;
        var names = {}, cs = getComputedStyle(document.documentElement), out = [];
        function walk(rules) {
          Array.prototype.forEach.call(rules || [], function (rule) {
            if (rule.cssRules && !rule.selectorText) { walk(rule.cssRules); return; }
            if (!rule.selectorText || !/(^|,)\s*:root\b/.test(rule.selectorText)) return;
            for (var i = 0; i < rule.style.length; i++) if (rule.style[i].indexOf('--') === 0) names[rule.style[i]] = 1;
          });
        }
        Array.prototype.forEach.call(document.styleSheets, function (sheet) {
          try { walk(sheet.cssRules); } catch (err) { /* a sheet of another origin: not ours */ }
        });
        Object.keys(names).sort().forEach(function (n) {
          var v = cs.getPropertyValue(n).trim();
          if (v) out.push(n + ': ' + v.replace(/[<>{}]/g, '') + ';');
        });
        widgetTokenCss = ':root { ' + out.join(' ') + ' }';
        return widgetTokenCss;
      }

      // Runs INSIDE the frame (serialised with toString), so it uses nothing from this page.
      function widgetFrameMain() {
        var draw = null, data = null, selected = null, state = {}, cleanups = [], queued = false;
        var root = document.getElementById('root');
        var fit = document.documentElement.classList.contains('fit'), lastSent = -1;
        // fit: tell the host how tall the drawing is, so the frame grows with it instead of scrolling inside.
        // A frame on a hidden screen has no layout (width 0, height 0): reporting that would shrink it to its minimum.
        function sendSize() {
          if (!fit || root.clientWidth === 0) return;
          var h = Math.ceil(root.scrollHeight);
          if (h !== lastSent) { lastSent = h; send({ type: 'size', height: h }); }
        }
        function send(msg) { msg.poc = 'widget'; parent.postMessage(msg, '*'); }
        function fail(err) { send({ type: 'error', message: String(err && err.message ? err.message : err).slice(0, 300) }); }
        window.onerror = function (message) { fail(message); return true; };
        window.addEventListener('unhandledrejection', function (ev) { fail(ev.reason); });
        window.__pocWidgetDefine = function (fn) { draw = fn; };
        window.__pocWidgetLoaded = function () {
          if (typeof draw !== 'function') fail('the widget script did not load — check it for a syntax error');
          send({ type: 'ready' });
        };
        function same(a, b) { return String(a == null ? '' : a).trim().toLowerCase() === String(b == null ? '' : b).trim().toLowerCase(); }
        function clone(v) { return v == null ? v : JSON.parse(JSON.stringify(v)); }
        function entityOf(name) {
          var all = (data && data.entities) || {}, keys = Object.keys(all);
          for (var i = 0; i < keys.length; i++) if (keys[i] === name || same(all[keys[i]].name, name)) return keys[i];
          return null;
        }
        function token(name) { return getComputedStyle(document.documentElement).getPropertyValue(name).trim(); }
        function make(ns, tag, attrs, parentEl) {
          var el = ns ? document.createElementNS(ns, tag) : document.createElement(tag);
          Object.keys(attrs || {}).forEach(function (k) {
            var v = attrs[k];
            if (v == null || v === false) return;
            if (k === 'text') el.textContent = String(v);
            else if (k === 'style' && typeof v === 'object') Object.keys(v).forEach(function (p) { el.style.setProperty(p, v[p]); });
            else if (k.indexOf('on') === 0 && typeof v === 'function') el.addEventListener(k.slice(2), v);
            else if (k === 'class' && ns) el.setAttribute('class', v);
            else if (k === 'class') el.className = v;
            else el.setAttribute(k, v === true ? '' : String(v));
          });
          if (parentEl) parentEl.appendChild(el);
          return el;
        }
        var api = {
          objects: function () { var all = (data && data.entities) || {}; return Object.keys(all).map(function (k) { return all[k].name; }); },
          records: function (name) { var e = entityOf(name); return e ? clone(data.entities[e].records) : []; },
          get: function (name, id) {
            var e = entityOf(name), list = e ? data.entities[e].records : [];
            for (var i = 0; i < list.length; i++) if (String(list[i].id) === String(id)) return clone(list[i]);
            return null;
          },
          meta: function (name) { var e = entityOf(name); return e ? clone(data.entities[e].meta) : null; },
          text: function (name, rec, key) {
            var e = entityOf(name), t = e && rec ? data.entities[e].texts[String(rec.id)] : null;
            if (t && key in t) return t[key];
            var v = rec ? rec[key] : '';
            return Array.isArray(v) ? v.join(', ') : (v == null ? '' : String(v));
          },
          tone: function (name, rec) {
            var e = entityOf(name), m = e ? data.entities[e].meta : null, st = m && m.status && rec ? rec[m.status] : '';
            var t = 'secondary', tones = (m && m.tones) || {};
            for (var k in tones) if (same(k, st)) t = tones[k];
            var base = t === 'secondary' ? 'neutral' : t;
            return { name: t, color: token('--color-' + base), bg: token('--color-' + base + '-bg'), fg: token('--color-' + base + '-fg') };
          },
          token: token,
          el: function (tag, attrs, parentEl) { return make(null, tag, attrs, parentEl); },
          svg: function (tag, attrs, parentEl) { return make('http://www.w3.org/2000/svg', tag, attrs, parentEl); },
          size: function () { return { width: root.clientWidth, height: root.clientHeight }; },
          select: function (name, id) {
            var e = name == null ? null : entityOf(name);
            selected = e ? { object: data.entities[e].name, id: String(id) } : null;
            send({ type: 'select', entity: e, id: e ? String(id) : null });
          },
          selected: function () { return selected ? clone(selected) : null; },
          open: function (name, id) { var e = entityOf(name); if (e) send({ type: 'open', entity: e, id: String(id) }); },
          actions: function (id) {
            var main = data && data.main, rec = main ? api.get(main, id) : null, m = rec ? api.meta(main) : null;
            var st = m && m.status ? rec[m.status] : '';
            return ((data && data.actions) || [])
              .filter(function (a) { return rec && (!a.when || same(a.when, st)); })
              .map(function (a) { return { task: a.task, label: a.label }; });
          },
          action: function (name, id) { send({ type: 'action', action: String(name == null ? '' : name), id: String(id) }); },
          state: state,
          onCleanup: function (fn) { if (typeof fn === 'function') cleanups.push(fn); },
          empty: function (text) { return make(null, 'div', { 'class': 'widget-empty', text: text || 'Nothing to show yet.' }, root); }
        };
        function render() {
          queued = false;
          if (typeof draw !== 'function' || !data) return;
          cleanups.splice(0).forEach(function (fn) { try { fn(); } catch (err) { fail(err); } });
          while (root.firstChild) root.removeChild(root.firstChild);
          try {
            draw(root, api);
            send({ type: 'drawn', nodes: root.getElementsByTagName('*').length });
            sendSize();
          } catch (err) { fail(err); }
        }
        function later() { if (!queued) { queued = true; requestAnimationFrame(render); } }
        window.addEventListener('message', function (ev) {
          var m = ev.data;
          if (ev.source !== parent || !m || m.poc !== 'widget') return;
          if (m.type === 'data') { data = m.data; render(); }
          else if (m.type === 'selected') {
            var e = m.entity ? entityOf(m.entity) : null;
            var next = e ? { object: data.entities[e].name, id: String(m.id) } : null;
            if (JSON.stringify(next) !== JSON.stringify(selected)) { selected = next; later(); }
          }
        });
        var lastW = -1, lastH = -1;
        new ResizeObserver(function () {
          // fit: the height follows the drawing, so only a new width calls for a new draw (redrawing on our own
          // height would loop); a height change is just reported.
          if (fit) { sendSize(); if (root.clientWidth === lastW) return; }
          else if (root.clientWidth === lastW && root.clientHeight === lastH) return;
          lastW = root.clientWidth; lastH = root.clientHeight;
          if (lastW > 0) later();
        }).observe(root);
      }

      // The frame's document: CSP first (no network, inline code only), then the tokens, the frame's base style, the
      // widget's CSS and its code. "</" and "<!-" + "-" are written so they cannot close the inline element, and no
      // literal closing body tag: the dev server (Browser Link) injects its script before the first one it finds.
      function widgetSrcdoc(spec) {
        function inert(text) { return String(text || '').replace(/<\//g, '<\\/').replace(/<\!--/g, '<\\!--'); }
        return '<!DOCTYPE html><html><head><meta charset="utf-8">'
          + '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; script-src \'unsafe-inline\'; style-src \'unsafe-inline\'; img-src data:; font-src data:">'
          + '<style>' + widgetTokens() + '\n'
          + 'html, body { margin: 0; height: 100%; background: transparent; font-family: var(--font-family-base); '
          + 'font-size: var(--font-size-md); line-height: var(--line-height-base); color: var(--color-text); }\n'
          + '#root { position: relative; height: 100%; overflow: auto; }\n'
          + 'html.fit, html.fit body { height: auto; overflow: hidden; } html.fit #root { height: auto; overflow: visible; }\n'
          + '.widget-empty { display: flex; align-items: center; justify-content: center; height: 100%; color: var(--color-text-muted); }</style>'
          + '<style>' + inert(spec.style) + '</style>'
          + '<\/head><body><div id="root"></div>'
          + '<script>(' + widgetFrameMain.toString() + ')();<\/script>'
          + '<script>__pocWidgetDefine(function (root, api) {\n' + inert(spec.script) + '\n});<\/script>'
          + '<script>__pocWidgetLoaded();<\/script>'
          + '<\/body><\/html>';
      }

      // What the frame gets of the store: per declared object its meta, its records and their display texts.
      function widgetData(host, store) {
        var spec = host.__widgetSpec, entities = {};
        Object.keys(spec.entities || {}).forEach(function (e) {
          var meta = store.meta(e);
          if (!meta) return;
          var records = store.records(e), texts = {};
          records.forEach(function (rec) {
            var t = {};
            (meta.fields || []).forEach(function (f) { t[f.key] = store.text(e, rec, f.key); });
            texts[String(rec.id)] = t;
          });
          entities[e] = {
            name: meta.name,
            meta: {
              name: meta.name, title: meta.title, key: meta.key, status: meta.status, states: meta.states, tones: meta.tones,
              fields: (meta.fields || []).map(function (f) { return { key: f.key, name: f.name, type: f.type, reference: f.reference || null }; })
            },
            records: records,
            texts: texts
          };
        });
        // The row actions of the screen, as the selection bar carries them (one button per action, data-when = the
        // status it is open to), so api.actions can tell the widget which buttons a record may show.
        var bar = vizBar(host), actions = [];
        if (bar && spec.main) Array.prototype.forEach.call(bar.querySelectorAll('[data-poc-action]'), function (b) {
          actions.push({ task: b.getAttribute('data-poc-action'), label: (b.textContent || '').trim(), when: b.getAttribute('data-when') || '' });
        });
        return { entities: entities, main: spec.main || null, actions: actions };
      }
      // api.action: select the record, then press the matching button of the selection bar — the same click a person
      // would make there. A name that is no row action of the screen, or one the record's status does not allow, is
      // a widget bug: the widget shows it as its error so the runtime check reports it.
      function widgetAction(host, store, name, id) {
        var spec = host.__widgetSpec || {}, e = spec.main, rec = e && store ? store.get(e, id) : null;
        if (!rec) {
          host.__widgetFault = 'api.action("' + name + '"): no ' + (e || 'main object') + ' record with id ' + id;
          widgetState(host, 'error', host.__widgetFault);
          return;
        }
        var item = vizItem(store, e, spec.entities[e].source || {}, rec);
        item.entity = e;
        vizSelect(host, item);
        var want = String(name).trim().toLowerCase(), bar = vizBar(host), hit = null, any = false;
        Array.prototype.forEach.call(bar ? bar.querySelectorAll('[data-poc-action]') : [], function (b) {
          var task = (b.getAttribute('data-poc-action') || '').toLowerCase(), label = (b.textContent || '').trim().toLowerCase();
          if (task !== want && label !== want) return;
          any = true;
          if (!hit && !b.hidden) hit = b;
        });
        if (hit) { hit.click(); return; }
        // Kept until the page reloads: the frame reports "drawn" right after the call, which would clear it.
        host.__widgetFault = any
          ? 'api.action("' + name + '") is not open to a record in status "' + (item.state || '') + '" — draw only what api.actions(id) returns'
          : 'api.action("' + name + '") is not a row action of this screen — use a task or label from api.actions(id)';
        widgetState(host, 'error', host.__widgetFault);
      }
      function widgetState(host, state, detail) {
        host.setAttribute('data-widget-state', state);
        if (state === 'error') {
          host.setAttribute('data-widget-error', detail || 'unknown error');
          var box = host.querySelector('.widget-error') || host.appendChild(document.createElement('div'));
          box.className = 'widget-error';
          box.setAttribute('role', 'alert');
          box.textContent = 'This widget failed: ' + (detail || 'unknown error');
        } else if (state === 'ready') {
          host.removeAttribute('data-widget-error');
          var old = host.querySelector('.widget-error');
          if (old) old.remove();
        }
      }
      function widgetPost(host, msg) {
        var frame = host.querySelector('iframe.poc-widget-frame');
        msg.poc = 'widget';
        if (frame && frame.contentWindow) frame.contentWindow.postMessage(msg, '*');
      }
      function widgetMount(host) {
        if (host.__widgetSpec) return;
        var spec = vizSpec(host, 'data-widget');
        host.__widgetSpec = spec;
        host.__vizEntities = Object.keys(spec.entities || {});
        host.__vizOnSelect = function (item) {
          widgetPost(host, { type: 'selected', entity: item ? (item.entity || host.getAttribute('data-poc-entity')) : null, id: item ? item.id : null });
        };
        host.setAttribute('style', '--widget-h: ' + (spec.height || 360) + 'px');
        var frame = document.createElement('iframe');
        frame.className = 'poc-widget-frame';
        frame.setAttribute('sandbox', 'allow-scripts');
        frame.setAttribute('title', spec.title || host.getAttribute('data-poc-widget') || 'Widget');
        frame.setAttribute('loading', 'eager');
        widgetState(host, 'loading');
        host.appendChild(frame);
        frame.srcdoc = widgetSrcdoc(spec);
      }
      window.addEventListener('message', function (ev) {
        var m = ev.data;
        if (!m || m.poc !== 'widget') return;
        var host = null;
        Array.prototype.some.call(document.querySelectorAll('.poc-widget'), function (h) {
          var f = h.querySelector('iframe.poc-widget-frame');
          if (f && f.contentWindow === ev.source) { host = h; return true; }
          return false;
        });
        if (!host) return;
        var store = window.pocStore, spec = host.__widgetSpec || {};
        if (m.type === 'ready') { if (store) widgetPost(host, { type: 'data', data: widgetData(host, store) }); }
        else if (m.type === 'drawn') {
          host.setAttribute('data-widget-nodes', String(m.nodes | 0));
          if (host.__widgetFault) widgetState(host, 'error', host.__widgetFault); else widgetState(host, 'ready');
        }
        else if (m.type === 'error') widgetState(host, 'error', String(m.message || ''));
        else if (m.type === 'size' && spec.fit) {
          // Capped so a drawing that keeps growing cannot stretch the page without end.
          var h = Math.min(Math.max(m.height | 0, spec.height || 160), 6000);
          host.style.setProperty('--widget-h', h + 'px');
        }
        else if (m.type === 'action' && store) widgetAction(host, store, String(m.action || ''), String(m.id || ''));
        else if ((m.type === 'select' || m.type === 'open') && store) {
          var e = m.entity && spec.entities && spec.entities[m.entity] ? m.entity : null;
          var rec = e ? store.get(e, m.id) : null;
          var item = rec ? vizItem(store, e, spec.entities[e].source || {}, rec) : null;
          if (item) item.entity = e;
          if (m.type === 'select') vizSelect(host, item);
          else if (item) vizOpen(host, item);
        }
      });
      vizLive('.poc-widget', function (host, store) {
        if (host.__widgetSpec) widgetPost(host, { type: 'data', data: widgetData(host, store) });
      });
      Array.prototype.forEach.call(document.querySelectorAll('.poc-widget[data-widget]'), widgetMount);
