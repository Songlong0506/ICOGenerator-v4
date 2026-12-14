      // Popups / dialogs are NATIVE BOOTSTRAP MODALS — opened via data-bs-toggle="modal"
      // (incl. the pinned User/Imprint items) and closed via data-bs-dismiss / the × / a backdrop
      // click. Bootstrap's JS bundle (loaded just above) handles all of that, so there is nothing
      // to wire here.

      // Action feedback. A POC has no backend, so controls that aren't a Bootstrap modal trigger
      // still acknowledge the click with a toast: every .btn, plus placeholder links (href "#" or
      // empty) the way tables render inline "Edit" / "Delete". Real links (with a destination),
      // the sidebar nav and Bootstrap modal open/close triggers are left alone.
      var toastHost = document.getElementById('toastHost');
      function toast(msg) {
        if (!toastHost) return;
        var t = document.createElement('div');
        t.className = 'poc-toast';
        t.textContent = msg;
        toastHost.appendChild(t);
        requestAnimationFrame(function () { t.classList.add('show'); });
        setTimeout(function () { t.classList.remove('show'); setTimeout(function () { t.remove(); }, 200); }, 2200);
      }
      function actionLabel(el) {
        return (el.textContent || '').trim() || el.getAttribute('aria-label') || el.getAttribute('title') || 'Action';
      }
      document.querySelectorAll('.btn, a').forEach(function (b) {
        if (b.hasAttribute('data-bs-toggle') || b.hasAttribute('data-bs-dismiss')) return; // Bootstrap handles these
        if (b.hasAttribute('data-no-toast')) return; // the POC logic script drives this control and gives its own feedback
        // CRUD controls (below) give their own meaningful feedback ("Record added" …) — don't double-toast them.
        if (b.matches('[data-crud-add],[data-crud-save],[data-crud-edit],[data-crud-delete],[data-crud-toggle],[data-crud-reset]')) return;
        // Only a submit INSIDE a form gives its own feedback (CRUD save / "Saved" toast). A <button>
        // without a type attribute reports type "submit" too — outside a form it submits nothing,
        // so it still needs the click-toast or it feels dead.
        if (b.type === 'submit' && b.closest('form')) return;
        if (b.closest('.wizard-foot')) return; // pocWizard drives Back / Next / Finish and reports its own result
        var isLink = b.tagName === 'A' && !b.classList.contains('btn');
        if (isLink) {
          var href = b.getAttribute('href');
          if (href && href !== '#' && href.lastIndexOf('javascript:', 0) !== 0) return; // real destination — leave it
          if (b.closest('.sidebar')) return;                                            // sidebar nav handled above
        }
        b.addEventListener('click', function (e) {
          if (isLink) e.preventDefault();
          // A design action the logic script took over with pocAction() gives its own feedback.
          if (pocActionHandlers[b.getAttribute('data-poc-action')]) return;
          // A design action the POC runtime carries out (transition, delete, view, export) reports its own result.
          if (rtOwns(b)) return;
          toast(actionLabel(b));
        });
      });

