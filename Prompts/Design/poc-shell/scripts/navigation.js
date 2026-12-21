      var shell = document.getElementById('appShell');

      // Collapse / expand the whole sidebar
      var toggle = document.getElementById('sbToggle');
      if (toggle) toggle.addEventListener('click', function () { shell.classList.toggle('collapsed'); });

      // On a phone (same breakpoint as responsive.css) the open sidebar covers the whole content: start collapsed
      // to the icon rail, and fold it back after a screen is picked.
      var smallScreen = window.matchMedia ? window.matchMedia('(max-width: 760px)') : null;
      function isSmallScreen() { return !!(smallScreen && smallScreen.matches); }
      if (shell && isSmallScreen()) shell.classList.add('collapsed');

      // Navigate between sidebar "pages". The content region holds one .page-view per screen
      // (its data-view === the nav label that opens it). Clicking a leaf item (top-level or sub-item)
      // marks it active, updates the breadcrumb, and reveals the matching .page-view while hiding the
      // rest. If the content has NO .page-view sections, navigation just updates the breadcrumb so
      // legacy single-screen POCs keep working. Group headers only expand/collapse; User/Imprint open popups.
      var crumbEl = document.querySelector('.breadcrumb');
      var rootCrumb = 'Home';
      if (crumbEl) {
        var firstCrumb = crumbEl.textContent.split(/[›>»\/]/)[0].trim();
        if (firstCrumb) rootCrumb = firstCrumb;
      }
      function escHtml(s) {
        return s.replace(/[&<>"]/g, function (c) {
          return c === '&' ? '&amp;' : c === '<' ? '&lt;' : c === '>' ? '&gt;' : '&quot;';
        });
      }
      function navLabel(item) { var el = item && item.querySelector('.nav-label'); return el ? el.textContent.trim() : ''; }
      function setBreadcrumb(parts) {
        if (!crumbEl) return;
        crumbEl.innerHTML = parts.filter(Boolean).map(function (p, idx) {
          return (idx ? ' <span class="sep">›</span> ' : '') + escHtml(p);
        }).join('');
      }

      // View routing: reveal the .page-view whose data-view matches the clicked nav label.
      // The section list is read on every call (not cached at load) so screens injected later by the
      // page-logic script are routed too.
      var pageEl = document.querySelector('.page');
      function pageViews() { return pageEl ? pageEl.querySelectorAll('.page-view') : []; }
      function viewKey(s) { return (s || '').trim().toLowerCase(); }
      function showView(label) {
        var views = pageViews();
        if (!views.length) return false;                 // no per-screen sections: nothing to switch
        var key = viewKey(label), target = null;
        views.forEach(function (v) { if (viewKey(v.getAttribute('data-view')) === key) target = v; });
        if (!target) return false;                        // unknown screen: keep the current view visible
        // A screen belonging to ANOTHER role, opened from code (pocNavigate, a self-test scenario, the
        // audit's screen walk): switch VIEW AS to a role that owns it instead of revealing a screen the
        // current persona is not supposed to see.
        if (!roleAllows(target, currentRole)) {
          var owner = declaredRoles(target)[0];
          if (owner) setRole(owner, true);
        }
        views.forEach(function (v) { v.classList.toggle('active', v === target); });
        if (pageEl) pageEl.scrollTop = 0;
        return true;
      }

      function isNavGroupHead(item) {
        return !!(item.parentElement && item.parentElement.classList.contains('nav-group'));
      }

      // Open a menu item: active state + breadcrumb + view switch. This is the ONE place that does it —
      // both the click handler below and window.pocNavigate() call it, so navigation never depends on
      // dispatching a synthetic click (see pocNavigate for why that breaks).
      function activateNav(item) {
        if (!item) return false;
        if (isSmallScreen()) shell.classList.add('collapsed');
        else if (shell.classList.contains('collapsed')) shell.classList.remove('collapsed');
        document.querySelectorAll('.sidebar-nav .nav-item.active').forEach(function (n) { n.classList.remove('active'); });
        item.classList.add('active');
        var sub = item.closest('.nav-sub');
        var header = sub ? sub.parentElement.querySelector('.nav-item') : null;
        if (sub && sub.parentElement) sub.parentElement.classList.add('open');   // keep the parent group open
        setBreadcrumb(sub ? [rootCrumb, navLabel(header), navLabel(item)] : [rootCrumb, navLabel(item)]);
        return showView(navLabel(item));
      }

