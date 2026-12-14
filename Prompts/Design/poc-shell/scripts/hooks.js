      // ---- Hooks for the POC logic script (the POC_SCRIPT region below) ----
      // The generated page logic makes the spec's business rules actually behave (computed values,
      // sign/state flows, role simulation) and gets two shell services for that:
      //   pocToast(msg)      — the standard feedback toast.
      //   pocNavigate(label) — open a screen exactly as if its sidebar item was clicked (active
      //                        state, breadcrumb and view switch); falls back to switching the
      //                        .page-view directly when no menu item matches, e.g. a screen the
      //                        script opens from a button instead of the menu.
      //   pocChart(target, spec) / pocTree(target, nodes, opts) / pocSelect(target, id) /
      //   pocWizard(target, opts) / pocCalendar(target, opts) — the dashboard charts, the library's facet
      //                        tree, list + detail selection, multi-step forms and the calendar, each
      //                        documented with its code above.
      //   pocRole() / pocRoles() / pocSetRole(label) — the VIEW AS persona: read it while rendering
      //                        role-dependent data, list the declared roles, or switch from code.
      //                        Re-render on window.pocOnRoleChange(role) or the 'poc:rolechange'
      //                        event; the shell already hides the menu items that role cannot open.
      // Buttons the POC script fully handles should carry data-no-toast so the generic click-toast
      // above doesn't double up on the script's own feedback.
      //   pocData(entity)  — the sample records of a POC built from its screen spec (the inert
      //                        <template id="pocData"> the renderer writes): with an entity (camelCase
      //                        object name) a fresh copy of its records [{ id, <fieldKey>: value }], without
      //                        one the whole map { entity: { name, key, status, records } }. Keep the
      //                        script's state seeded from this so tables, KPIs and logic share one source.
      //                        Empty ({} / []) on a POC written as HTML.
      //   pocAction(task, fn) — run fn({ button, id, from, to, event }) when any button of a design
      //                        action (data-poc-action="T-n", as the screen-spec renderer writes them) is
      //                        clicked, on every screen and on rows drawn later; id = the data-id of the
      //                        row/card/detail holding the button. Such buttons skip the generic toast.
      var pocActionHandlers = {};
      window.pocAction = function (task, fn) {
        if (task && typeof fn === 'function') pocActionHandlers[task] = fn;
      };
      document.addEventListener('click', function (e) {
        var b = e.target && e.target.closest ? e.target.closest('[data-poc-action]') : null;
        if (!b || b.disabled) return;
        var fn = pocActionHandlers[b.getAttribute('data-poc-action')];
        if (!fn) return;
        var host = b.closest('[data-id]');
        fn({ button: b, id: host ? host.getAttribute('data-id') : null,
             from: b.getAttribute('data-from'), to: b.getAttribute('data-to'), event: e });
      });
      window.pocData = function (entity) {
        var tpl = document.getElementById('pocData'), all = {};
        if (tpl && tpl.content) {
          try { all = JSON.parse(tpl.content.textContent || '{}'); } catch (e) { all = {}; }
        }
        if (entity === undefined) return all;
        var hit = all[entity];
        return hit && hit.records ? JSON.parse(JSON.stringify(hit.records)) : [];
      };
      window.pocToast = toast;
      window.pocRole = function () { return currentRole; };
      window.pocRoles = function () { return roleItems().map(roleLabelOf); };
      window.pocSetRole = function (label) { return setRole(label, false); };
      window.pocNavigate = function (label) {
        var key = viewKey(label), match = null;
        document.querySelectorAll('.sidebar-nav .nav-item').forEach(function (item) {
          if (isNavGroupHead(item)) return;               // group header
          if (!match && viewKey(navLabel(item)) === key) match = item;
        });
        // Activate DIRECTLY — never match.click(). A synthetic click dispatched from inside a click
        // handler on that very item is swallowed by the DOM "click in progress" flag, so a page-logic
        // script calling pocNavigate() from its own menu handler would silently never switch the view.
        if (match) { activateNav(match); return true; }
        return showView(label);
      };
