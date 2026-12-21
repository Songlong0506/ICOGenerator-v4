      // ---- VIEW AS: role simulation owned by the SHELL -----------------------------------------
      // A POC has no backend, so a login screen can only be a fake gate: it hides every screen behind a
      // form that validates nothing, and the automated gates (the menu-click pass, the UAT drive) then
      // see nothing but that form. The persona is picked in the sidebar instead — one .view-as-item
      // button per role — and visibility is DECLARATIVE: a nav item or a .page-view section carries
      // data-roles="Role A,Role B"; no data-roles means "every role sees it".
      // BASE ROLE: in a factory everyone is an Employee (Manager, HOD, HR… included), so a screen the
      // Employee role may open is open to EVERY role. Same list as Contracts/Requirements/BaseRole.cs.
      var BASE_ROLES = ['employee', 'employees', 'nhân viên'];
      var currentRole = '';
      var roleSwitching = false;

      function roleItems() { return Array.prototype.slice.call(document.querySelectorAll('#viewAsList .view-as-item')); }
      function roleKey(s) { return (s || '').trim().toLowerCase(); }
      function roleLabelOf(btn) { return ((btn.getAttribute('data-role') || btn.textContent) || '').trim(); }
      function declaredRoles(el) {
        var raw = el && el.getAttribute ? (el.getAttribute('data-roles') || '') : '';
        return raw.split(',').map(function (r) { return r.trim(); }).filter(Boolean);
      }
      function roleAllows(el, role) {
        var list = declaredRoles(el);
        if (!list.length) return true;                    // untagged = visible to every role
        var key = roleKey(role);
        return list.some(function (r) {
          var k = roleKey(r);
          return k === key || BASE_ROLES.indexOf(k.replace(/\s+/g, ' ')) >= 0;
        });
      }

      // Hide what this role may not open. Only the MENU is filtered (never the sections themselves):
      // a hidden section would screenshot blank in the audit, while a hidden menu item is exactly what
      // "this role has no access" looks like in the real app.
      function applyRoleToNav(role) {
        document.querySelectorAll('.sidebar-nav .nav-item').forEach(function (item) {
          if (isNavGroupHead(item)) return;
          item.style.display = roleAllows(item, role) ? '' : 'none';
        });
        document.querySelectorAll('.sidebar-nav .nav-group').forEach(function (group) {
          var head = group.querySelector('.nav-item');
          var subs = Array.prototype.slice.call(group.querySelectorAll('.nav-sub .nav-item'));
          var anySub = subs.some(function (s) { return s.style.display !== 'none'; });
          group.style.display = ((!head || roleAllows(head, role)) && (!subs.length || anySub)) ? '' : 'none';
        });
      }

      // Buttons a role may not run: the renderer tags each action button with data-poc-roles="qc shift-leader"
      // (the task's actors, one token per role). ONE stylesheet rule per switch hides the rest, so rows the
      // runtime re-renders from a template follow without any script. Same token as PocRenderKit.RoleKey.
      function roleToken(role) { return roleKey(role).replace(/\s+/g, '-').replace(/["\\]/g, ''); }
      function applyRoleToActions(role) {
        var style = document.getElementById('pocRoleActions');
        if (!style) {
          style = document.createElement('style');
          style.id = 'pocRoleActions';
          document.head.appendChild(style);
        }
        style.textContent = '[data-poc-roles]:not([data-poc-roles~="' + roleToken(role) + '"]){display:none!important}';
      }

      function firstVisibleLeaf() {
        var found = null;
        document.querySelectorAll('.sidebar-nav .nav-item').forEach(function (item) {
          if (found || isNavGroupHead(item)) return;
          if (item.style.display === 'none') return;
          if (item.closest('.nav-group') && item.closest('.nav-group').style.display === 'none') return;
          found = item;
        });
        return found;
      }

      // reveal=false (a real switch) also opens the role's first screen when the current one is out of
      // its reach; reveal=true is the call from showView, which is already opening a screen itself.
      function setRole(role, reveal) {
        var match = null;
        roleItems().forEach(function (b) { if (!match && roleKey(roleLabelOf(b)) === roleKey(role)) match = b; });
        if (!match || roleSwitching) return false;
        roleSwitching = true;
        try {
          currentRole = roleLabelOf(match);
          roleItems().forEach(function (b) { b.classList.toggle('active', b === match); });
          var badge = document.getElementById('navUserRole');
          if (badge) { badge.textContent = currentRole; badge.hidden = false; }
          document.body.setAttribute('data-poc-role', currentRole);
          applyRoleToNav(currentRole);
          applyRoleToActions(currentRole);

          if (!reveal) {
            // Mở màn đầu tiên của vai khi màn đang xem không thuộc vai này, HOẶC khi mục menu đang active
            // vừa bị ẩn đi (người xem sẽ không thấy mình đang đứng ở đâu trong menu).
            var active = document.querySelector('section.page-view.active');
            var activeItem = document.querySelector('.sidebar-nav .nav-item.active');
            var group = activeItem ? activeItem.closest('.nav-group') : null;
            var itemHidden = !!activeItem && (activeItem.style.display === 'none' || (group && group.style.display === 'none'));
            if (!active || !roleAllows(active, currentRole) || itemHidden) {
              var leaf = firstVisibleLeaf();
              if (leaf) activateNav(leaf);
            }
          }
        } finally {
          roleSwitching = false;
        }
        // The page-logic script re-renders whatever depends on the persona (filtered lists, hidden
        // actions) from either hook — an event listener or a global function, whichever it declared.
        if (typeof window.pocOnRoleChange === 'function') { try { window.pocOnRoleChange(currentRole); } catch (e) { } }
        try { document.dispatchEvent(new CustomEvent('poc:rolechange', { detail: { role: currentRole } })); } catch (e) { }
        return true;
      }

      document.addEventListener('click', function (e) {
        var btn = e.target && e.target.closest ? e.target.closest('.view-as-item') : null;
        if (!btn) return;
        if (setRole(roleLabelOf(btn), false)) toast('Viewing as ' + currentRole);
      });

      // Fewer than two roles = nothing to switch between: keep the block out of the way.
      var viewAsBox = document.getElementById('viewAs');
      var declared = roleItems();
      if (viewAsBox) viewAsBox.hidden = declared.length < 2;
      if (declared.length) setRole(roleLabelOf(declared[0]), false);

      // Nav clicks are DELEGATED on the sidebar, not bound per element at load: any script that
      // re-renders the menu (innerHTML) would strip per-element listeners and leave every menu item
      // dead — breadcrumb changing while <main> keeps the old screen. With delegation the routing
      // survives any number of menu rebuilds (the role filter above included), and a rebuilt menu
      // needs no click handler of its own.
      document.addEventListener('click', function (e) {
        var item = e.target && e.target.closest ? e.target.closest('.sidebar-nav .nav-item') : null;
        if (!item) return;
        if (isNavGroupHead(item)) {                        // group header: only expands / collapses
          if (shell.classList.contains('collapsed')) { shell.classList.remove('collapsed'); return; }
          item.parentElement.classList.toggle('open');
          return;
        }
        activateNav(item);
      });

      // Keyboard: menu items are <div>s (a script may rebuild the menu), so the shell makes each one reachable
      // with Tab, opens it with Enter / Space, and tells assistive tech which screen is open (aria-current) and
      // whether a group is expanded. Re-applied whenever the menu changes.
      function navA11y() {
        document.querySelectorAll('.sidebar-nav .nav-item').forEach(function (item) {
          var head = isNavGroupHead(item);
          if (!item.hasAttribute('tabindex')) item.setAttribute('tabindex', '0');
          if (!item.hasAttribute('role')) item.setAttribute('role', head ? 'button' : 'link');
          if (head) item.setAttribute('aria-expanded', item.parentElement.classList.contains('open') ? 'true' : 'false');
          else if (item.classList.contains('active')) item.setAttribute('aria-current', 'page');
          else item.removeAttribute('aria-current');
        });
      }
      document.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter' && e.key !== ' ') return;
        var item = e.target.closest && e.target.closest('.sidebar-nav .nav-item');
        if (!item || item !== e.target) return;
        e.preventDefault();
        item.click();
      });
      var navBox = document.querySelector('.sidebar-nav');
      if (navBox && window.MutationObserver)
        new MutationObserver(navA11y).observe(navBox, { childList: true, subtree: true, attributes: true, attributeFilter: ['class'] });
      navA11y();

      // On load, reveal the active item's view; fall back to the first section so the page is never blank.
      if (pageViews().length) {
        var activeItem = document.querySelector('.sidebar-nav .nav-item.active');
        if (!showView(navLabel(activeItem)))
          pageViews().forEach(function (v, i) { v.classList.toggle('active', i === 0); });
      }

