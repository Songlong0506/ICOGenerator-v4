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
