      // ---- Calendar: window.pocCalendar(target, opts) ----
      // Month grid, Monday first, for the `calendar` screen pattern — the reader asks "what is on which day,
      // what is still free", which a table with a date column cannot answer at a glance.
      //   opts = { events: [{ id, date: 'YYYY-MM-DD', end?: 'YYYY-MM-DD', title, time?, tone? }],
      //            month?: 'YYYY-MM', onEventClick?(event), onDayClick?('YYYY-MM-DD') }
      // tone = success | warning | danger | info | secondary | primary — the SAME meaning as the status badges.
      // An event from date to end shows on every day between. Without opts.month the calendar opens on the
      // current month when it has events, else on the month of the first event; calling pocCalendar again
      // redraws with the new events and keeps the month the reader navigated to (unless opts.month is given).
      // A host narrower than 640px (a phone) gets the month's agenda list instead of the grid. Day cells are
      // clickable only when onDayClick is given. pocCalendar.month(t) → 'YYYY-MM'; pocCalendar.go(t, 'YYYY-MM').
      // Elements carrying data-calendar='{…opts JSON…}' are drawn on load.
      var CAL_MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
      var CAL_DAYS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];
      var CAL_TONES = ['primary', 'success', 'warning', 'danger', 'info', 'secondary'];
      var calRO = null;
      function calPad(n) { return (n < 10 ? '0' : '') + n; }
      function calKey(d) { return d.getFullYear() + '-' + calPad(d.getMonth() + 1) + '-' + calPad(d.getDate()); }
      function calYm(s) {
        var m = /^(\d{4})-(\d{2})/.exec(s || '');
        return m ? { y: +m[1], m: +m[2] - 1 } : null;
      }
      function calOn(events, key) {
        // ISO dates compare as strings; events without a date are ignored.
        return events.filter(function (ev) { return ev.date && ev.date.slice(0, 10) <= key && key <= (ev.end || ev.date).slice(0, 10); });
      }
      function calChip(ev) {
        var b = document.createElement('button');
        var label = (ev.time ? ev.time + ' ' : '') + (ev.title || '');
        b.type = 'button';
        b.className = 'cal-event tone-' + (CAL_TONES.indexOf(ev.tone) >= 0 ? ev.tone : 'primary');
        b.setAttribute('data-event-id', ev.id != null ? String(ev.id) : '');
        b.title = label;
        b.textContent = label;
        b.__pocEvent = ev;
        return b;
      }
      function calAgendaMode(host) { var w = host.clientWidth; return w > 0 && w < 640; }
      function drawCalendar(host) {
        var st = host.__pocCal, o = st.opts, events = o.events || [];
        var y = st.y, m = st.m, today = calKey(new Date());
        host.__pocCalAgenda = calAgendaMode(host);
        host.innerHTML = '';

        var head = document.createElement('div');
        head.className = 'cal-head';
        head.innerHTML = '<h3 class="cal-title"></h3><div class="cal-nav">'
          + '<button type="button" class="btn btn-outline-secondary btn-sm" data-cal="prev" aria-label="Previous month"><i class="bi bi-chevron-left"></i></button>'
          + '<button type="button" class="btn btn-outline-secondary btn-sm" data-cal="today">Today</button>'
          + '<button type="button" class="btn btn-outline-secondary btn-sm" data-cal="next" aria-label="Next month"><i class="bi bi-chevron-right"></i></button></div>';
        head.querySelector('.cal-title').textContent = CAL_MONTHS[m] + ' ' + y;
        host.appendChild(head);

        var daysInMonth = new Date(y, m + 1, 0).getDate();
        if (host.__pocCalAgenda) {
          var list = document.createElement('ul');
          list.className = 'cal-agenda';
          for (var d = 1; d <= daysInMonth; d++) {
            var day = new Date(y, m, d), key = calKey(day), on = calOn(events, key);
            if (!on.length) continue;
            var li = document.createElement('li');
            li.setAttribute('data-date', key);
            if (key === today) li.className = 'is-today';
            li.innerHTML = '<div class="cal-agenda-date">' + CAL_DAYS[(day.getDay() + 6) % 7] + '<b>' + d + '</b></div><div class="cal-agenda-events"></div>';
            on.forEach(function (ev) { li.querySelector('.cal-agenda-events').appendChild(calChip(ev)); });
            list.appendChild(li);
          }
          if (list.children.length) host.appendChild(list);
          else {
            var empty = document.createElement('div');
            empty.className = 'empty-state';
            empty.innerHTML = '<i class="bi bi-calendar3"></i><h3>Nothing scheduled this month</h3>';
            host.appendChild(empty);
          }
          return;
        }

        var grid = document.createElement('div');
        grid.className = 'cal-grid';
        grid.setAttribute('role', 'grid');
        CAL_DAYS.forEach(function (n) {
          var h = document.createElement('div');
          h.className = 'cal-dow';
          h.setAttribute('role', 'columnheader');
          h.textContent = n;
          grid.appendChild(h);
        });
        var offset = (new Date(y, m, 1).getDay() + 6) % 7;
        var cells = Math.ceil((offset + daysInMonth) / 7) * 7;
        for (var i = 0; i < cells; i++) {
          var date = new Date(y, m, 1 - offset + i), k = calKey(date), dow = (date.getDay() + 6) % 7;
          var cell = document.createElement('div');
          cell.className = 'cal-day' + (date.getMonth() !== m ? ' is-outside' : '') + (dow >= 5 ? ' is-weekend' : '')
            + (k === today ? ' is-today' : '') + (typeof o.onDayClick === 'function' ? ' is-clickable' : '');
          cell.setAttribute('role', 'gridcell');
          cell.setAttribute('data-date', k);
          cell.innerHTML = '<span class="cal-num">' + date.getDate() + '</span>';
          var on = calOn(events, k);
          on.slice(0, 3).forEach(function (ev) { cell.appendChild(calChip(ev)); });
          if (on.length > 3) {
            var more = document.createElement('span');
            more.className = 'cal-more';
            more.textContent = '+' + (on.length - 3) + ' more';
            more.title = on.slice(3).map(function (ev) { return ev.title; }).join(', ');
            cell.appendChild(more);
          }
          grid.appendChild(cell);
        }
        host.appendChild(grid);
      }
      function pocCalendar(target, opts) {
        var host = pocEl(target);
        if (!host) { console.warn('pocCalendar: target not found', target); return null; }
        opts = opts || {};
        var events = opts.events || [];
        var start = calYm(opts.month) || (host.__pocCal ? { y: host.__pocCal.y, m: host.__pocCal.m } : null);
        if (!start) {
          var now = new Date(), thisMonth = calKey(now).slice(0, 7);
          var dated = events.filter(function (ev) { return ev.date; }).map(function (ev) { return ev.date.slice(0, 10); }).sort();
          start = !dated.length || dated.some(function (d) { return d.slice(0, 7) === thisMonth; })
            ? { y: now.getFullYear(), m: now.getMonth() } : calYm(dated[0]);
        }
        host.classList.add('calendar');
        host.__pocCal = { opts: opts, y: start.y, m: start.m };
        if (!host.__pocCalWired) {
          host.__pocCalWired = true;
          host.addEventListener('click', function (e) {
            var st = host.__pocCal, nav = e.target.closest('[data-cal]');
            if (nav) {
              var a = nav.getAttribute('data-cal'), now = new Date();
              if (a === 'today') { st.y = now.getFullYear(); st.m = now.getMonth(); }
              else { var d = new Date(st.y, st.m + (a === 'next' ? 1 : -1), 1); st.y = d.getFullYear(); st.m = d.getMonth(); }
              drawCalendar(host);
              return;
            }
            var chip = e.target.closest('.cal-event');
            if (chip) { if (typeof st.opts.onEventClick === 'function') st.opts.onEventClick(chip.__pocEvent); return; }
            var cell = e.target.closest('.cal-day');
            if (cell && typeof st.opts.onDayClick === 'function') st.opts.onDayClick(cell.getAttribute('data-date'));
          });
        }
        if (!calRO && window.ResizeObserver) {
          calRO = new ResizeObserver(function (entries) {
            window.requestAnimationFrame(function () {
              entries.forEach(function (en) {
                var h = en.target;
                if (h.isConnected && h.__pocCal && calAgendaMode(h) !== h.__pocCalAgenda) drawCalendar(h);
              });
            });
          });
        }
        if (calRO && !host.__pocCalObserved) { calRO.observe(host); host.__pocCalObserved = true; }
        drawCalendar(host);
        return host;
      }
      pocCalendar.month = function (target) {
        var host = pocEl(target), st = host && host.__pocCal;
        return st ? st.y + '-' + calPad(st.m + 1) : '';
      };
      pocCalendar.go = function (target, ym) {
        var host = pocEl(target), st = host && host.__pocCal, to = calYm(ym);
        if (!st || !to) return;
        st.y = to.y;
        st.m = to.m;
        drawCalendar(host);
      };
      window.pocCalendar = pocCalendar;

