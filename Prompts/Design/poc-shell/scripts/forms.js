      // ---- Forms: errors in place, unsaved changes ----
      // For every form of the POC (workflow forms of the runtime, CRUD forms, a page script's own forms):
      //   - errors in place: a field that fails its rules (required, pattern, min/max, a business rule set with
      //     setCustomValidity) gets aria-invalid="true", so its .invalid-feedback (tied by aria-describedby) shows
      //     under it and a screen reader announces it. Once the form was submitted with errors (.was-validated)
      //     every field is re-checked as the user types: the message goes away the moment the value is right.
      //     Save stays enabled: pressing it shows what is missing, which a disabled button never explains.
      //   - unsaved changes: a dialog whose form differs from what it opened with does not close on a click
      //     outside or Escape (it nudges, like Bootstrap's static backdrop, and says why); Cancel and × still
      //     discard on purpose. A page form with changes asks before the person leaves it through the menu.
      //     A form is clean again after it is saved or reset. Navigation from code (pocNavigate, the audit's
      //     test clicks) is never stopped: only a person's own click is asked about.
      // pocFormDirty(form) → true while the form has unsaved changes; pocFormClean(form) takes the current values
      // as saved (for a page script that saves a form itself).
      function fmFields(form) {
        return Array.prototype.slice.call(form.querySelectorAll('input[name], select[name], textarea[name]'))
          .filter(function (f) { return f.type !== 'hidden' && f.type !== 'submit' && f.type !== 'button'; });
      }
      function fmSnap(form) {
        return JSON.stringify(fmFields(form).map(function (f) {
          return f.type === 'checkbox' || f.type === 'radio' ? f.checked : f.type === 'file' ? (f.files && f.files.length) : f.value;
        }));
      }
      function pocFormClean(form) { if (form) form.__pocClean = fmSnap(form); }
      function pocFormDirty(form) {
        if (!form || form.__pocClean === undefined) return false;
        return fmSnap(form) !== form.__pocClean;
      }
      window.pocFormClean = pocFormClean;
      window.pocFormDirty = pocFormDirty;
      function fmMark(f) {
        if (!f || !f.willValidate) return;
        if (f.checkValidity()) f.removeAttribute('aria-invalid'); else f.setAttribute('aria-invalid', 'true');
      }
      // 'invalid' does not bubble: listen in the capture phase. Fired by checkValidity() on each failing field.
      document.addEventListener('invalid', function (ev) {
        if (ev.target && ev.target.setAttribute) ev.target.setAttribute('aria-invalid', 'true');
      }, true);
      function fmRecheck(ev) {
        var f = ev.target, form = f && f.form;
        if (!form || !f.willValidate) return;
        if (form.classList.contains('was-validated') || f.hasAttribute('aria-invalid')) fmMark(f);
      }
      document.addEventListener('input', fmRecheck);
      document.addEventListener('change', fmRecheck);
      // A form put back to empty (reset, or opened for another record) starts clean and without errors. The
      // values a script fills right after reset() count as the starting point, hence the tick.
      document.addEventListener('reset', function (ev) {
        var form = ev.target;
        if (!form || !form.querySelectorAll) return;
        form.querySelectorAll('[aria-invalid]').forEach(function (f) { f.removeAttribute('aria-invalid'); });
        setTimeout(function () { pocFormClean(form); }, 0);
      }, true);
      document.addEventListener('submit', function (ev) {
        var form = ev.target;
        setTimeout(function () {
          if (!form || !form.isConnected) return;
          // Saved (no field left invalid): what is in the form now is the saved state.
          if (!form.querySelector(':invalid, .poc-form-error')) pocFormClean(form);
        }, 0);
      });
      document.addEventListener('shown.bs.modal', function (ev) {
        ev.target.querySelectorAll && ev.target.querySelectorAll('form').forEach(pocFormClean);
      });
      document.querySelectorAll('form').forEach(pocFormClean);

      function fmDirtyIn(root) {
        return root ? Array.prototype.slice.call(root.querySelectorAll('form')).filter(pocFormDirty)[0] || null : null;
      }
      function fmNudge(modal) {
        modal.classList.add('modal-static');
        setTimeout(function () { modal.classList.remove('modal-static'); }, 300);
        toast('You have unsaved changes. Save them or press Cancel to discard.');
      }
      // A click on the backdrop of a dialog with unsaved changes. Bootstrap closes on mousedown + click on the
      // .modal element itself; stopping both before they reach it keeps the dialog open.
      var fmDown = null;
      document.addEventListener('mousedown', function (ev) { fmDown = ev.target; }, true);
      document.addEventListener('click', function (ev) {
        var modal = ev.target;
        if (!modal.classList || !modal.classList.contains('modal') || !modal.classList.contains('show') || fmDown !== modal) return;
        if (!fmDirtyIn(modal)) return;
        ev.stopPropagation();
        ev.preventDefault();
        fmNudge(modal);
      }, true);
      document.addEventListener('keydown', function (ev) {
        if (ev.key !== 'Escape') return;
        var modal = ev.target.closest && ev.target.closest('.modal.show');
        if (!modal && document.activeElement === document.body) modal = document.querySelector('.modal.show');
        if (!modal || !fmDirtyIn(modal)) return;
        ev.stopPropagation();
        ev.preventDefault();
        fmNudge(modal);
      }, true);
      // Leaving a page form with changes through the menu (click, or Enter / Space on a menu item) asks first.
      function fmGuardNav(ev, item) {
        if (!item || isNavGroupHead(item) || item.classList.contains('active')) return;
        var section = document.querySelector('.page .page-view.active');
        var form = section && Array.prototype.slice.call(section.querySelectorAll('form')).filter(function (f) { return !f.closest('.modal') && pocFormDirty(f); })[0];
        if (!form) return;
        ev.stopPropagation();
        ev.preventDefault();
        pocConfirm({ title: 'Leave without saving?', text: 'The changes you made on this page will be lost.', confirm: 'Leave page', danger: true })
          .then(function (r) {
            if (!r.ok) return;
            form.reset();
            pocFormClean(form);
            activateNav(item);
          });
      }
      document.addEventListener('click', function (ev) {
        if (ev.isTrusted) fmGuardNav(ev, ev.target.closest && ev.target.closest('.sidebar-nav .nav-item'));
      }, true);
      document.addEventListener('keydown', function (ev) {
        if (ev.isTrusted && (ev.key === 'Enter' || ev.key === ' ') && ev.target.matches && ev.target.matches('.sidebar-nav .nav-item')) fmGuardNav(ev, ev.target);
      }, true);
