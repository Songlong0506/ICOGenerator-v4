      // ---- Screen states for review: Normal / Loading / Empty / Error / No access ----
      // A real screen is not always full of data, and the production app has to design every state, not only
      // the happy one. A POC built from its screen spec (it carries <template id="pocData">) gets a small
      // "Screen state" picker in the top bar, so whoever reviews or builds from the POC sees, on each screen:
      //   loading    the skeleton shown while the data loads (no spinner over an empty page);
      //   empty      the first-use state: what the list is for and the action that fills it;
      //   error      the data could not load: a plain message and Try again (back to Normal here);
      //   forbidden  the page a person without access lands on.
      // The picker only changes what the screen SHOWS: the records stay, and opening another screen goes back to
      // Normal. The panel replaces everything under the page header (.page-head stays, so the title and the
      // context are right). pocViewState(state?) reads or sets the state of the active screen from a script.
      // A POC written as HTML (no #pocData) gets no picker.
      var vsOn = !!document.getElementById('pocData');
      var VS_STATES = [['', 'Normal'], ['loading', 'Loading'], ['empty', 'Empty'], ['error', 'Error'], ['forbidden', 'No access']];
      function vsEsc(v) { var d = document.createElement('div'); d.textContent = v == null ? '' : String(v); return d.innerHTML; }
      function vsActive() { return document.querySelector('.page .page-view.active'); }
      function vsNoun(section) {
        var host = section.querySelector('[data-poc-entity]'), e = host && host.getAttribute('data-poc-entity');
        var meta = e && window.pocStore ? window.pocStore.meta(e) : null;
        return meta && meta.plural ? meta.plural.toLowerCase() : 'records';
      }
      // The screen's own create action (the primary button of the page header), so the empty state leads
      // straight to the action that fills the list.
      function vsCreate(section) {
        var primary = section.querySelector('.page-head .page-actions .btn-primary');
        return primary ? primary.outerHTML : '';
      }
      function vsSkeleton(section) {
        var rows = '';
        for (var i = 0; i < 6; i++) rows += '<div class="skeleton-row"><span class="skeleton"></span><span class="skeleton"></span><span class="skeleton"></span><span class="skeleton"></span></div>';
        var kpis = section.querySelector('.kpi-grid, .kpi-row') ? '<div class="skeleton-kpis"><span class="skeleton"></span><span class="skeleton"></span><span class="skeleton"></span></div>' : '';
        return kpis + '<div class="card skeleton-card" aria-hidden="true"><div class="skeleton-row skeleton-head"><span class="skeleton"></span></div>' + rows + '</div>'
          + '<span class="visually-hidden">Loading ' + vsEsc(vsNoun(section)) + '…</span>';
      }
      function vsPanel(section, state) {
        var title = section.getAttribute('data-view') || 'this page';
        if (state === 'loading') return vsSkeleton(section);
        if (state === 'empty')
          return '<div class="empty-state"><i class="bi bi-inbox" aria-hidden="true"></i><h3>No ' + vsEsc(vsNoun(section)) + ' yet</h3>'
            + '<p>When there are ' + vsEsc(vsNoun(section)) + ', they show up here.</p>' + vsCreate(section) + '</div>';
        if (state === 'error')
          return '<div class="empty-state is-error" role="alert"><i class="bi bi-exclamation-triangle" aria-hidden="true"></i><h3>We couldn’t load '
            + vsEsc(title) + '</h3><p>Check your connection and try again. If it keeps happening, contact support.</p>'
            + '<button type="button" class="btn btn-outline-primary btn-sm" data-view-state-retry data-no-toast>Try again</button></div>';
        if (state === 'forbidden')
          return '<div class="empty-state is-locked"><i class="bi bi-lock" aria-hidden="true"></i><h3>You don’t have access to ' + vsEsc(title) + '</h3>'
            + '<p>Ask your administrator for access if you need this page.</p></div>';
        return '';
      }
      function vsSet(section, state) {
        if (!section) return;
        var panel = section.querySelector(':scope > .view-state-panel');
        if (!state) {
          section.removeAttribute('data-view-state');
          if (panel) panel.remove();
        } else {
          if (!panel) {
            panel = document.createElement('div');
            panel.className = 'view-state-panel';
            panel.setAttribute('aria-live', 'polite');
            var head = section.querySelector(':scope > .page-head');
            section.insertBefore(panel, head ? head.nextSibling : section.firstChild);
          }
          section.setAttribute('data-view-state', state);
          panel.setAttribute('aria-busy', state === 'loading' ? 'true' : 'false');
          panel.innerHTML = vsPanel(section, state);
        }
        var picker = document.getElementById('pocViewState');
        if (picker && picker.value !== state) picker.value = state;
      }
      function pocViewState(state) {
        var section = vsActive();
        if (state === undefined) return section ? section.getAttribute('data-view-state') || '' : '';
        vsSet(section, state || '');
        return state || '';
      }
      window.pocViewState = pocViewState;
      if (vsOn) {
        var vsBar = document.querySelector('.topbar'), vsSpacer = vsBar && vsBar.querySelector('.topbar-spacer');
        if (vsBar) {
          var vsBox = document.createElement('label');
          vsBox.className = 'view-state-picker';
          vsBox.title = 'Preview the states every screen of the real app must handle';
          vsBox.innerHTML = '<span>Screen state</span><select class="form-select form-select-sm" id="pocViewState">'
            + VS_STATES.map(function (s) { return '<option value="' + s[0] + '">' + s[1] + '</option>'; }).join('') + '</select>';
          vsBar.insertBefore(vsBox, vsSpacer ? vsSpacer.nextSibling : null);
        }
        document.addEventListener('change', function (ev) {
          if (ev.target && ev.target.id === 'pocViewState') vsSet(vsActive(), ev.target.value);
        });
        document.addEventListener('click', function (ev) {
          if (ev.target.closest && ev.target.closest('[data-view-state-retry]')) vsSet(ev.target.closest('.page-view'), '');
        });
        // Another screen opens in its normal state: the picker previews one screen at a time.
        new MutationObserver(function () {
          var active = vsActive();
          document.querySelectorAll('.page .page-view[data-view-state]').forEach(function (s) { if (s !== active) vsSet(s, ''); });
          var picker = document.getElementById('pocViewState');
          if (picker) picker.value = active ? active.getAttribute('data-view-state') || '' : '';
        }).observe(document.querySelector('.page') || document.body, { attributes: true, attributeFilter: ['class'], subtree: true });
      }
