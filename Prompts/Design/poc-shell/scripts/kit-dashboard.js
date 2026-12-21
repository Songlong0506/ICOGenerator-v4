      // ---- Dashboard charts: window.pocChart(target, spec) ----
      // The content may not load a chart library, so the shell draws a small, dependency-free SVG set:
      //   bar (grouped, or stacked:true) · line · area · hbar (ranked categories) · donut (part of a
      //   whole, max 6 slices — the tail folds into "Other") · spark (trend line inside a KPI tile) ·
      //   pareto (causes largest first + cumulative-% line + 80% line) · waterfall (start: { label, value }
      //   stepping down by each group to the remainder; endLabel names the last bar).
      // spec = { type, labels: [...], series: [{ name, data: [...], color? }] — or data: [...] for a
      //          single series — stacked?, height?, prefix?, suffix?, format?(v), centerLabel?, title? }
      // Series take --chart-1…8 in the order given (color: n pins slot n). Calling it again redraws in
      // place, so the page script re-calls it after every state change. A chart on a hidden screen is
      // drawn when the screen opens (ResizeObserver; redraws are deferred to the next frame so the
      // observer never reports a resize loop). Elements carrying data-chart='{…JSON spec…}' are drawn
      // on load. window.pocChart.format(value, { prefix, suffix, compact }) formats KPI numbers alike.
      var SVGNS = 'http://www.w3.org/2000/svg';
      var chartTip = null, chartRO = null;
      // Colours come from the design tokens (tokens.css) so SVG marks match the CSS; the literal is only a
      // fallback for a page that lost its token sheet.
      function chartToken(name, fallback) {
        return getComputedStyle(document.documentElement).getPropertyValue(name).trim() || fallback;
      }
      function chartPalette() {
        var out = [];
        for (var i = 1; i <= 8; i++) out.push(chartToken('--chart-' + i, '#007bc0'));
        return out;
      }
      function svgEl(name, attrs, parent) {
        var n = document.createElementNS(SVGNS, name);
        for (var k in attrs) if (attrs[k] != null) n.setAttribute(k, attrs[k]);
        if (parent) parent.appendChild(n);
        return n;
      }
      function svgText(parent, x, y, text, attrs) {
        var t = svgEl('text', Object.assign({ x: x, y: y }, attrs || {}), parent);
        t.textContent = text;
        return t;
      }
      function clipText(s, maxChars) {
        s = String(s == null ? '' : s);
        return s.length > maxChars ? s.slice(0, Math.max(1, maxChars - 1)) + '…' : s;
      }
      function chartNum(spec, v, full) {
        if (v == null || isNaN(v)) return '–';
        if (typeof spec.format === 'function') return String(spec.format(v));
        var a = Math.abs(v), body;
        if (full || a < 1000) body = a.toLocaleString('en', { maximumFractionDigits: a < 10 ? 2 : 1 });
        else if (a >= 1e9) body = +(a / 1e9).toFixed(1) + 'B';
        else if (a >= 1e6) body = +(a / 1e6).toFixed(1) + 'M';
        else body = +(a / 1e3).toFixed(1) + 'K';
        return (v < 0 ? '-' : '') + (spec.prefix || '') + body + (spec.suffix || '');
      }
      function chartSeries(spec) {
        var pal = chartPalette();
        var list = spec.series || [{ name: spec.name || '', data: spec.data || [] }];
        if (list.length > 8) console.warn('pocChart: at most 8 series — fold the rest into "Other"');
        return list.slice(0, 8).map(function (s, i) {
          var c = s.color;
          if (typeof c === 'number') c = pal[Math.min(8, Math.max(1, c)) - 1];
          return {
            name: s.name || '',
            color: c || pal[i],
            data: (s.data || []).map(function (v) { return v == null || v === '' || isNaN(v) ? null : +v; })
          };
        });
      }
      function niceScale(lo, hi, count) {
        if (lo === hi) hi = lo + 1;
        var raw = (hi - lo) / Math.max(1, count), mag = Math.pow(10, Math.floor(Math.log(raw) / Math.LN10)), r = raw / mag;
        var step = (r <= 1 ? 1 : r <= 2 ? 2 : r <= 2.5 ? 2.5 : r <= 5 ? 5 : 10) * mag;
        var a = Math.floor(lo / step) * step, b = Math.ceil(hi / step) * step, ticks = [];
        if (a === b) b = a + step;
        for (var v = a; v <= b + step / 2; v += step) ticks.push(+v.toFixed(10));
        return { lo: a, hi: b, ticks: ticks };
      }
      // Rounded data-end (4px), square at the baseline: the bar grows from yBase to yEnd.
      function barPath(x, w, yBase, yEnd, round) {
        var h = Math.abs(yBase - yEnd), r = round ? Math.min(4, w / 2, h) : 0, up = yEnd < yBase;
        if (!r) return 'M' + x + ',' + Math.min(yBase, yEnd) + 'h' + w + 'v' + h + 'h' + (-w) + 'Z';
        if (up) return 'M' + x + ',' + yBase + 'V' + (yEnd + r) + 'A' + r + ',' + r + ' 0 0 1 ' + (x + r) + ',' + yEnd +
          'H' + (x + w - r) + 'A' + r + ',' + r + ' 0 0 1 ' + (x + w) + ',' + (yEnd + r) + 'V' + yBase + 'Z';
        return 'M' + x + ',' + yBase + 'V' + (yEnd - r) + 'A' + r + ',' + r + ' 0 0 0 ' + (x + r) + ',' + yEnd +
          'H' + (x + w - r) + 'A' + r + ',' + r + ' 0 0 0 ' + (x + w) + ',' + (yEnd - r) + 'V' + yBase + 'Z';
      }
      function chartTipShow(e, title, rows) {
        if (!chartTip) {
          chartTip = document.createElement('div');
          chartTip.className = 'poc-chart-tip';
          document.body.appendChild(chartTip);
        }
        chartTip.innerHTML = '<div class="tip-title">' + escHtml(title) + '</div>' + rows.map(function (r) {
          return '<div class="tip-row"><span class="chart-sw" style="background:' + r.color + '"></span><span>' +
            escHtml(r.name) + '</span><b>' + escHtml(r.value) + '</b></div>';
        }).join('');
        chartTip.classList.add('show');
        var box = chartTip.getBoundingClientRect(), x = e.clientX + 14, y = e.clientY + 14;
        if (x + box.width > window.innerWidth - 8) x = e.clientX - box.width - 14;
        if (y + box.height > window.innerHeight - 8) y = e.clientY - box.height - 14;
        chartTip.style.left = Math.max(8, x) + 'px';
        chartTip.style.top = Math.max(8, y) + 'px';
      }
      function chartTipHide() { if (chartTip) chartTip.classList.remove('show'); }
      function onHover(node, show, hide) {
        node.addEventListener('pointermove', show);
        node.addEventListener('pointerdown', show);
        node.addEventListener('pointerleave', hide);
      }
      function markOn(svg, attr, value) {
        svg.classList.add('hovering');
        svg.querySelectorAll('.mark').forEach(function (m) { m.classList.toggle('on', m.getAttribute(attr) === String(value)); });
      }
      function markOff(svg) { svg.classList.remove('hovering'); chartTipHide(); }

      function drawCartesian(host, spec, w, series) {
        var labels = spec.labels || [];
        var n = Math.max(labels.length, series.reduce(function (m, s) { return Math.max(m, s.data.length); }, 0));
        var isBar = spec.type === 'bar', stacked = isBar && !!spec.stacked && series.length > 1;
        var H = spec.height || 240, mt = 18, mb = 28, mr = 12;
        var lo = 0, hi = 0, i, k;
        for (i = 0; i < n; i++) {
          if (stacked) {
            var pos = 0, neg = 0;
            series.forEach(function (s) { var v = s.data[i] || 0; if (v >= 0) pos += v; else neg += v; });
            hi = Math.max(hi, pos); lo = Math.min(lo, neg);
          } else series.forEach(function (s) { var v = s.data[i]; if (v != null) { hi = Math.max(hi, v); lo = Math.min(lo, v); } });
        }
        var sc = niceScale(lo, hi, Math.max(3, Math.round((H - mt - mb) / 48)));
        var tickText = sc.ticks.map(function (t) { return chartNum(spec, t); });
        var ml = 10 + Math.max.apply(null, tickText.map(function (t) { return t.length; })) * 6.6;
        var pw = Math.max(10, w - ml - mr), ph = H - mt - mb, band = pw / Math.max(1, n);
        var y = function (v) { return mt + ph - (v - sc.lo) / (sc.hi - sc.lo) * ph; };
        var cx = function (j) { return ml + band * j + band / 2; };
        var svg = svgEl('svg', { viewBox: '0 0 ' + w + ' ' + H, width: w, height: H });

        var grid = svgEl('g', { 'class': 'grid' }, svg);
        sc.ticks.forEach(function (t, j) {
          var yy = Math.round(y(t)) + .5;
          svgEl('line', { x1: ml, x2: w - mr, y1: yy, y2: yy, 'class': t === 0 ? 'zero' : null }, grid);
          svgText(grid, ml - 8, yy + 4, tickText[j], { 'text-anchor': 'end' });
        });
        var longest = labels.reduce(function (m, l) { return Math.max(m, String(l).length); }, 1);
        var every = Math.max(1, Math.ceil((Math.min(longest, 14) * 6.4 + 8) / band));
        for (i = 0; i < n; i += every)
          svgText(svg, cx(i), H - 8, clipText(labels[i], Math.max(3, Math.min(14, Math.floor(band * every / 6.4)))), { 'text-anchor': 'middle' });

        var marks = svgEl('g', {}, svg), zeroY = y(0);
        if (isBar) {
          var ns = stacked ? 1 : series.length, gap = 2;
          var bw = Math.max(2, Math.min(24, (band * 0.72 - gap * (ns - 1)) / ns)), gw = bw * ns + gap * (ns - 1);
          for (i = 0; i < n; i++) {
            if (stacked) {
              var up = 0, down = 0, topPos = -1, topNeg = -1;
              series.forEach(function (s, j) { var v = s.data[i] || 0; if (v > 0) topPos = j; else if (v < 0) topNeg = j; });
              series.forEach(function (s, j) {
                var v = s.data[i] || 0;
                if (!v) return;
                var base = v > 0 ? up : down, end = base + v, first = base === 0;
                var yb = y(base) + (first ? 0 : (v > 0 ? -gap / 2 : gap / 2)), ye = y(end) + (j === (v > 0 ? topPos : topNeg) ? 0 : (v > 0 ? gap / 2 : -gap / 2));
                if (Math.abs(yb - ye) >= .5)
                  svgEl('path', { d: barPath(cx(i) - bw / 2, bw, yb, ye, j === topPos || j === topNeg), fill: s.color, 'class': 'mark', 'data-i': i }, marks);
                if (v > 0) up = end; else down = end;
              });
              var lbl = chartNum(spec, up);
              if (up > 0 && band >= lbl.length * 6.6 + 4) svgText(marks, cx(i), y(up) - 6, lbl, { 'text-anchor': 'middle', 'class': 'val' });
            } else {
              series.forEach(function (s, j) {
                var v = s.data[i];
                if (v == null) return;
                var x = cx(i) - gw / 2 + j * (bw + gap);
                svgEl('path', { d: barPath(x, bw, zeroY, y(v), true), fill: s.color, 'class': 'mark', 'data-i': i }, marks);
                if (series.length === 1) {
                  var t = chartNum(spec, v);
                  if (band >= t.length * 6.6 + 4) svgText(marks, cx(i), v >= 0 ? y(v) - 6 : y(v) + 14, t, { 'text-anchor': 'middle', 'class': 'val' });
                }
              });
            }
          }
        } else {
          series.forEach(function (s) {
            var d = '', area = '', pen = false, last = null, segStart = null;
            s.data.forEach(function (v, j) {
              if (v == null) {
                if (pen && spec.type === 'area') area += 'L' + last[0] + ',' + zeroY + 'L' + segStart + ',' + zeroY + 'Z';
                pen = false; return;
              }
              var p = [cx(j), y(v)];
              if (!pen) { segStart = p[0]; area += 'M' + p[0] + ',' + zeroY + 'L' + p[0] + ',' + p[1]; }
              else area += 'L' + p[0] + ',' + p[1];
              d += (pen ? 'L' : 'M') + p[0] + ',' + p[1];
              pen = true; last = p;
            });
            if (!last) return;
            if (spec.type === 'area') {
              if (pen) area += 'L' + last[0] + ',' + zeroY + 'L' + segStart + ',' + zeroY + 'Z';
              svgEl('path', { d: area, fill: s.color, 'fill-opacity': .1, stroke: 'none' }, marks);
            }
            svgEl('path', { d: d, fill: 'none', stroke: s.color, 'stroke-width': 2, 'stroke-linejoin': 'round', 'stroke-linecap': 'round' }, marks);
            svgEl('circle', { cx: last[0], cy: last[1], r: 4, fill: s.color, stroke: chartToken('--color-surface', '#fff'), 'stroke-width': 2 }, marks);
          });
          if (series.length === 1) {
            var data = series[0].data, li = data.length - 1;
            while (li >= 0 && data[li] == null) li--;
            if (li >= 0) svgText(marks, Math.min(cx(li), w - mr), y(data[li]) - 10, chartNum(spec, data[li]), { 'text-anchor': cx(li) > w - 60 ? 'end' : 'middle', 'class': 'val' });
          }
        }

        // Hover layer: one full-height band per category, so the hit target is never smaller than the slot.
        var cross = null, dots = [];
        if (!isBar) {
          cross = svgEl('line', { 'class': 'crosshair', x1: 0, x2: 0, y1: mt, y2: mt + ph, visibility: 'hidden' }, svg);
          dots = series.map(function (s) { return svgEl('circle', { r: 4, fill: s.color, stroke: chartToken('--color-surface', '#fff'), 'stroke-width': 2, visibility: 'hidden' }, svg); });
        }
        for (i = 0; i < n; i++) (function (j) {
          var hit = svgEl('rect', { 'class': 'hit', x: ml + band * j, y: mt, width: band, height: ph }, svg);
          onHover(hit, function (e) {
            if (isBar) markOn(svg, 'data-i', j);
            else {
              cross.setAttribute('x1', cx(j)); cross.setAttribute('x2', cx(j)); cross.setAttribute('visibility', 'visible');
              dots.forEach(function (dot, q) {
                var v = series[q].data[j];
                if (v == null) { dot.setAttribute('visibility', 'hidden'); return; }
                dot.setAttribute('cx', cx(j)); dot.setAttribute('cy', y(v)); dot.setAttribute('visibility', 'visible');
              });
            }
            var rows = series.map(function (s) { return { color: s.color, name: s.name || spec.name || 'Value', value: chartNum(spec, s.data[j], true) }; });
            if (stacked) rows.push({ color: 'transparent', name: 'Total', value: chartNum(spec, series.reduce(function (t, s) { return t + (s.data[j] || 0); }, 0), true) });
            chartTipShow(e, labels[j] == null ? '' : labels[j], rows);
          }, function () {
            markOff(svg);
            if (cross) { cross.setAttribute('visibility', 'hidden'); dots.forEach(function (dot) { dot.setAttribute('visibility', 'hidden'); }); }
          });
        })(i);
        host.appendChild(svg);

        if (series.length > 1) {
          var legend = document.createElement('div');
          legend.className = 'chart-legend';
          legend.innerHTML = series.map(function (s) {
            return '<span><span class="chart-sw' + (isBar ? '' : ' line') + '" style="background:' + s.color + '"></span>' + escHtml(s.name) + '</span>';
          }).join('');
          host.appendChild(legend);
        }
        return svg;
      }

      function drawHbar(host, spec, w, series) {
        var s = series[0], labels = spec.labels || [], n = Math.max(labels.length, s.data.length);
        var rowH = 32, bh = 14, H = n * rowH;
        var values = s.data.map(function (v) { return Math.max(0, v || 0); });
        var max = Math.max.apply(null, values.concat([0])) || 1;
        var longest = labels.reduce(function (m, l) { return Math.max(m, String(l).length); }, 1);
        var labW = Math.min(Math.round(w * 0.38), 8 + longest * 6.8);
        var valW = 12 + values.reduce(function (m, v) { return Math.max(m, chartNum(spec, v).length); }, 1) * 7;
        var x0 = labW + 10, pw = Math.max(10, w - x0 - valW);
        var svg = svgEl('svg', { viewBox: '0 0 ' + w + ' ' + H, width: w, height: H });
        for (var i = 0; i < n; i++) (function (j) {
          var cy = j * rowH + rowH / 2, len = values[j] / max * pw, top = cy - bh / 2, bot = cy + bh / 2, r = Math.min(4, len, bh / 2);
          svgText(svg, labW, cy + 4, clipText(labels[j], Math.max(4, Math.floor(labW / 6.8))), { 'text-anchor': 'end', 'class': 'cat' });
          if (len >= .5) svgEl('path', {
            d: 'M' + x0 + ',' + top + 'H' + (x0 + len - r) + 'A' + r + ',' + r + ' 0 0 1 ' + (x0 + len) + ',' + (top + r) +
               'V' + (bot - r) + 'A' + r + ',' + r + ' 0 0 1 ' + (x0 + len - r) + ',' + bot + 'H' + x0 + 'Z',
            fill: s.color, 'class': 'mark', 'data-i': j
          }, svg);
          svgText(svg, x0 + len + 6, cy + 4, chartNum(spec, s.data[j]), { 'class': 'val' });
          var hit = svgEl('rect', { 'class': 'hit', x: 0, y: j * rowH, width: w, height: rowH }, svg);
          onHover(hit, function (e) {
            markOn(svg, 'data-i', j);
            chartTipShow(e, labels[j] == null ? '' : labels[j], [{ color: s.color, name: s.name || spec.name || 'Value', value: chartNum(spec, s.data[j], true) }]);
          }, function () { markOff(svg); });
        })(i);
        host.appendChild(svg);
        return svg;
      }

      // Pareto: categories largest first, a cumulative-% line on a 0–100% right axis and a dashed 80% line — the
      // "which few causes make most of the loss" chart (downtime reasons by minutes, defects by count).
      function drawPareto(host, spec, w, series) {
        var s = series[0], labels = spec.labels || [];
        var pairs = labels.map(function (l, i) { return [l, Math.max(0, s.data[i] || 0)]; }).sort(function (a, b) { return b[1] - a[1]; });
        var n = pairs.length, total = pairs.reduce(function (t, p) { return t + p[1]; }, 0);
        if (!n || !total) return null;
        var H = spec.height || 260, mt = 18, mb = 30, mr = 40;
        var sc = niceScale(0, pairs[0][1], Math.max(3, Math.round((H - mt - mb) / 48)));
        var tickText = sc.ticks.map(function (t) { return chartNum(spec, t); });
        var ml = 10 + Math.max.apply(null, tickText.map(function (t) { return t.length; })) * 6.6;
        var pw = Math.max(10, w - ml - mr), ph = H - mt - mb, band = pw / n;
        var y = function (v) { return mt + ph - (v - sc.lo) / (sc.hi - sc.lo) * ph; };
        var yp = function (p) { return mt + ph - p / 100 * ph; };
        var cx = function (j) { return ml + band * j + band / 2; };
        var svg = svgEl('svg', { viewBox: '0 0 ' + w + ' ' + H, width: w, height: H });
        var grid = svgEl('g', { 'class': 'grid' }, svg);
        sc.ticks.forEach(function (t, j) {
          var yy = Math.round(y(t)) + .5;
          svgEl('line', { x1: ml, x2: w - mr, y1: yy, y2: yy, 'class': t === 0 ? 'zero' : null }, grid);
          svgText(grid, ml - 8, yy + 4, tickText[j], { 'text-anchor': 'end' });
        });
        [0, 50, 100].forEach(function (p) { svgText(grid, w - mr + 6, yp(p) + 4, p + '%', { 'text-anchor': 'start' }); });
        var y80 = Math.round(yp(80)) + .5;
        svgEl('line', { x1: ml, x2: w - mr, y1: y80, y2: y80, 'class': 'pareto-ref', stroke: chartToken('--color-danger', '#e00'), 'stroke-dasharray': '4 4', 'stroke-width': 1 }, svg);
        svgText(svg, w - mr - 4, y80 - 4, '80%', { 'text-anchor': 'end', 'class': 'val' });
        var every = Math.max(1, Math.ceil((Math.min(14, pairs.reduce(function (m, p) { return Math.max(m, String(p[0]).length); }, 1)) * 6.4 + 8) / band));
        var bw = Math.max(4, Math.min(40, band * 0.68)), cum = 0, line = '', points = [];
        var marks = svgEl('g', {}, svg);
        pairs.forEach(function (p, j) {
          cum += p[1];
          var pct = cum / total * 100;
          points.push(pct);
          svgEl('path', { d: barPath(cx(j) - bw / 2, bw, y(0), y(p[1]), true), fill: s.color, 'class': 'mark', 'data-i': j }, marks);
          line += (j ? 'L' : 'M') + cx(j) + ',' + yp(pct);
          if (j % every === 0) svgText(svg, cx(j), H - 10, clipText(p[0], Math.max(3, Math.min(14, Math.floor(band * every / 6.4)))), { 'text-anchor': 'middle' });
        });
        var lineColor = chartToken('--chart-2', '#18837e');
        svgEl('path', { d: line, fill: 'none', stroke: lineColor, 'stroke-width': 2, 'stroke-linejoin': 'round' }, marks);
        points.forEach(function (pct, j) { svgEl('circle', { cx: cx(j), cy: yp(pct), r: 3, fill: lineColor }, marks); });
        pairs.forEach(function (p, j) {
          var hit = svgEl('rect', { 'class': 'hit', x: ml + band * j, y: mt, width: band, height: ph }, svg);
          onHover(hit, function (e) {
            markOn(svg, 'data-i', j);
            chartTipShow(e, String(p[0]), [
              { color: s.color, name: s.name || spec.name || 'Value', value: chartNum(spec, p[1], true) },
              { color: lineColor, name: 'Cumulative', value: Math.round(points[j] * 10) / 10 + '%' }
            ]);
          }, function () { markOff(svg); });
        });
        host.appendChild(svg);
        return svg;
      }

      // Waterfall: a starting total (spec.start = { label, value }), each loss stepping down largest first, then the
      // remainder — planned time → each downtime reason → run time. Without a start the steps build up to a total.
      function drawWaterfall(host, spec, w, series) {
        var s = series[0], labels = spec.labels || [], start = spec.start;
        var steps = labels.map(function (l, i) { return [String(l), Math.max(0, s.data[i] || 0)]; })
          .filter(function (p) { return p[1] > 0; }).sort(function (a, b) { return b[1] - a[1]; });
        var sum = steps.reduce(function (t, p) { return t + p[1]; }, 0);
        if (!steps.length && !(start && start.value)) return null;
        var down = !!start, top = down ? Math.max(+start.value || 0, sum) : sum;
        var bars = [];
        if (down) bars.push({ label: start.label || 'Total', from: 0, to: +start.value || 0, kind: 'total' });
        var level = down ? (+start.value || 0) : 0;
        steps.forEach(function (p) {
          var next = down ? level - p[1] : level + p[1];
          bars.push({ label: p[0], from: level, to: next, kind: down ? 'loss' : 'gain', value: p[1] });
          level = next;
        });
        bars.push({ label: down ? (spec.endLabel || 'Remaining') : (spec.endLabel || 'Total'), from: 0, to: level, kind: 'total' });
        var H = spec.height || 260, mt = 18, mb = 30, mr = 12;
        var lo = Math.min(0, level), sc = niceScale(lo, top, Math.max(3, Math.round((H - mt - mb) / 48)));
        var tickText = sc.ticks.map(function (t) { return chartNum(spec, t); });
        var ml = 10 + Math.max.apply(null, tickText.map(function (t) { return t.length; })) * 6.6;
        var pw = Math.max(10, w - ml - mr), ph = H - mt - mb, band = pw / bars.length;
        var y = function (v) { return mt + ph - (v - sc.lo) / (sc.hi - sc.lo) * ph; };
        var cx = function (j) { return ml + band * j + band / 2; };
        var svg = svgEl('svg', { viewBox: '0 0 ' + w + ' ' + H, width: w, height: H });
        var grid = svgEl('g', { 'class': 'grid' }, svg);
        sc.ticks.forEach(function (t, j) {
          var yy = Math.round(y(t)) + .5;
          svgEl('line', { x1: ml, x2: w - mr, y1: yy, y2: yy, 'class': t === 0 ? 'zero' : null }, grid);
          svgText(grid, ml - 8, yy + 4, tickText[j], { 'text-anchor': 'end' });
        });
        var colors = { total: chartToken('--chart-1', '#007bc0'), loss: chartToken('--color-danger', '#e00'), gain: chartToken('--color-success', '#00884a') };
        var bw = Math.max(4, Math.min(44, band * 0.66)), marks = svgEl('g', {}, svg);
        var every = Math.max(1, Math.ceil((Math.min(14, bars.reduce(function (m, b) { return Math.max(m, b.label.length); }, 1)) * 6.4 + 8) / band));
        bars.forEach(function (b, j) {
          var y1 = y(b.from), y2 = y(b.to), hi = Math.min(y1, y2), h = Math.max(1, Math.abs(y1 - y2));
          svgEl('rect', { x: cx(j) - bw / 2, y: hi, width: bw, height: h, rx: 3, fill: colors[b.kind], 'class': 'mark', 'data-i': j }, marks);
          if (j < bars.length - 1) {
            var ly = Math.round(y(b.to)) + .5;
            svgEl('line', { x1: cx(j) + bw / 2, x2: cx(j + 1) - bw / 2, y1: ly, y2: ly, stroke: chartToken('--color-border', '#c1c7cc'), 'stroke-dasharray': '3 3' }, marks);
          }
          var amount = b.kind === 'total' ? b.to : b.value, text = (b.kind === 'loss' ? '−' : '') + chartNum(spec, amount);
          if (band >= text.length * 6.6 + 4) svgText(marks, cx(j), hi - 6, text, { 'text-anchor': 'middle', 'class': 'val' });
          if (j % every === 0) svgText(svg, cx(j), H - 10, clipText(b.label, Math.max(3, Math.min(14, Math.floor(band * every / 6.4)))), { 'text-anchor': 'middle' });
          var hit = svgEl('rect', { 'class': 'hit', x: ml + band * j, y: mt, width: band, height: ph }, svg);
          onHover(hit, function (e) {
            markOn(svg, 'data-i', j);
            chartTipShow(e, b.label, [{ color: colors[b.kind], name: b.kind === 'loss' ? 'Loss' : b.kind === 'gain' ? 'Adds' : 'Total', value: chartNum(spec, amount, true) }]);
          }, function () { markOff(svg); });
        });
        host.appendChild(svg);
        return svg;
      }

      function drawDonut(host, spec, w, series) {
        var pal = chartPalette(), labels = spec.labels || [];
        var items = series[0].data.map(function (v, i) {
          return { label: labels[i] == null ? '#' + (i + 1) : String(labels[i]), value: Math.max(0, v || 0), color: pal[i % 8] };
        });
        if (items.length > 6) {
          var rest = items.slice(5).reduce(function (t, it) { return t + it.value; }, 0);
          items = items.slice(0, 5).concat([{ label: 'Other', value: rest, color: chartToken('--chart-other', '#9aa5ae') }]);
        }
        var total = items.reduce(function (t, it) { return t + it.value; }, 0);
        if (!total) return null;
        var D = Math.min(spec.height || 190, w), R = D / 2, r = R * 0.64, c = R;
        var wrap = document.createElement('div');
        wrap.className = 'donut-wrap';
        var svg = svgEl('svg', { viewBox: '0 0 ' + D + ' ' + D, width: D, height: D });
        var legend = document.createElement('div');
        legend.className = 'donut-legend';
        var a0 = -Math.PI / 2;
        function pt(rad, a) { return (c + rad * Math.cos(a)) + ',' + (c + rad * Math.sin(a)); }
        items.forEach(function (it, i) {
          if (!it.value) return;
          var frac = it.value / total, a1 = a0 + frac * 2 * Math.PI, large = frac > .5 ? 1 : 0, d;
          if (frac >= .9999) {
            d = 'M' + pt(R, -Math.PI / 2) + 'A' + R + ',' + R + ' 0 1 1 ' + pt(R, Math.PI / 2 - 1e-4 + Math.PI) + 'Z' +
                'M' + pt(r, -Math.PI / 2) + 'A' + r + ',' + r + ' 0 1 0 ' + pt(r, Math.PI / 2 - 1e-4 + Math.PI) + 'Z';
          } else {
            d = 'M' + pt(R, a0) + 'A' + R + ',' + R + ' 0 ' + large + ' 1 ' + pt(R, a1) +
                'L' + pt(r, a1) + 'A' + r + ',' + r + ' 0 ' + large + ' 0 ' + pt(r, a0) + 'Z';
          }
          var pct = Math.round(frac * 1000) / 10 + '%';
          var slice = svgEl('path', { d: d, fill: it.color, stroke: chartToken('--color-surface', '#fff'), 'stroke-width': 2, 'fill-rule': 'evenodd', 'class': 'mark', 'data-i': i }, svg);
          var show = function (e) {
            markOn(svg, 'data-i', i);
            legend.classList.add('hovering');
            legend.querySelectorAll('[data-i]').forEach(function (row) { row.classList.toggle('on', row.getAttribute('data-i') === String(i)); });
            chartTipShow(e, it.label, [{ color: it.color, name: pct, value: chartNum(spec, it.value, true) }]);
          };
          var hide = function () { markOff(svg); legend.classList.remove('hovering'); };
          onHover(slice, show, hide);
          a0 = a1;
        });
        svgText(svg, c, c + 2, chartNum(spec, total), { 'text-anchor': 'middle', 'class': 'center-val' });
        svgText(svg, c, c + 20, spec.centerLabel || 'Total', { 'text-anchor': 'middle' });
        legend.innerHTML = items.map(function (it, i) {
          return '<div data-i="' + i + '"><span class="chart-sw" style="background:' + it.color + '"></span><span class="lbl" title="' + escHtml(it.label) + '">' +
            escHtml(it.label) + '</span><span class="num">' + escHtml(chartNum(spec, it.value)) + '</span><span class="pct">' +
            (Math.round(it.value / total * 1000) / 10) + '%</span></div>';
        }).join('');
        wrap.appendChild(svg);
        wrap.appendChild(legend);
        host.appendChild(wrap);
        return svg;
      }

      function drawSpark(host, spec, w, series) {
        var data = series[0].data.filter(function (v) { return v != null; });
        if (!data.length) return null;
        var H = spec.height || 36, pad = 5, min = Math.min.apply(null, data), max = Math.max.apply(null, data);
        if (min === max) { min -= 1; max += 1; }
        var x = function (i) { return pad + i * (w - 2 * pad) / Math.max(1, data.length - 1); };
        var y = function (v) { return pad + (1 - (v - min) / (max - min)) * (H - 2 * pad); };
        var d = data.map(function (v, i) { return (i ? 'L' : 'M') + x(i) + ',' + y(v); }).join('');
        var accent = series[0].color;
        var svg = svgEl('svg', { viewBox: '0 0 ' + w + ' ' + H, width: w, height: H, 'aria-hidden': 'true' });
        svgEl('path', { d: d + 'L' + x(data.length - 1) + ',' + H + 'L' + x(0) + ',' + H + 'Z', fill: accent, 'fill-opacity': .08 }, svg);
        svgEl('path', { d: d, 'class': 'spark-line', fill: 'none', 'stroke-width': 2, 'stroke-linejoin': 'round', 'stroke-linecap': 'round' }, svg);
        svgEl('circle', { cx: x(data.length - 1), cy: y(data[data.length - 1]), r: 3.5, fill: accent, stroke: chartToken('--color-surface', '#fff'), 'stroke-width': 2 }, svg);
        host.appendChild(svg);
        return svg;
      }

      function drawChart(host) {
        var spec = host.__pocChart;
        if (!spec) return;
        var w = Math.floor(host.clientWidth);
        if (!w) return;                                    // hidden screen: the ResizeObserver draws it on open
        host.__pocChartW = w;
        host.innerHTML = '';
        var series = chartSeries(spec), type = spec.type || 'bar';
        var hasData = series.some(function (s) { return s.data.some(function (v) { return v != null; }); }) || (type === 'waterfall' && spec.start && spec.start.value);
        var svg = !hasData ? null
          : type === 'donut' ? drawDonut(host, spec, w, series)
          : type === 'hbar' ? drawHbar(host, spec, w, series)
          : type === 'pareto' ? drawPareto(host, spec, w, series)
          : type === 'waterfall' ? drawWaterfall(host, spec, w, series)
          : type === 'spark' ? drawSpark(host, spec, w, series)
          : drawCartesian(host, spec, w, series);
        if (!svg) { host.innerHTML = '<div class="poc-chart-empty">' + escHtml(spec.empty || 'No data') + '</div>'; return; }
        if (type === 'spark') return;
        // Screen readers get the numbers, not "image": a short summary of every value plotted.
        var labels = spec.labels || [];
        var summary = labels.map(function (l, i) {
          return l + ' ' + series.map(function (s) { return chartNum(spec, s.data[i], true); }).join(' / ');
        }).join(', ');
        svg.setAttribute('role', 'img');
        svg.setAttribute('aria-label', clipText((spec.title || 'Chart') + (summary ? ': ' + summary : ''), 600));
      }

      function pocChart(target, spec) {
        var host = typeof target === 'string' ? document.querySelector(target) : target;
        if (!host) { console.warn('pocChart: target not found', target); return null; }
        host.classList.add('poc-chart');
        host.__pocChart = spec || {};
        if (!chartRO && window.ResizeObserver) {
          chartRO = new ResizeObserver(function (entries) {
            window.requestAnimationFrame(function () {
              entries.forEach(function (en) {
                var h = en.target;
                if (h.isConnected && Math.floor(h.clientWidth) !== h.__pocChartW) drawChart(h);
              });
            });
          });
        }
        if (chartRO && !host.__pocChartObserved) { chartRO.observe(host); host.__pocChartObserved = true; }
        drawChart(host);
        return host;
      }
      pocChart.format = function (v, opts) { opts = opts || {}; return chartNum(opts, v, !opts.compact); };
      window.pocChart = pocChart;
      document.querySelectorAll('[data-chart]').forEach(function (h) {
        try { pocChart(h, JSON.parse(h.getAttribute('data-chart'))); }
        catch (err) { console.warn('pocChart: invalid data-chart JSON', err); }
      });

