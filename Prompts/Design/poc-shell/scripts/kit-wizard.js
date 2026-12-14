      // ---- Multi-step form: .wizard + window.pocWizard(target, opts) ----
      // Static markup: <div class="wizard" id="…"> <ol class="steps wizard-steps"><li>Step</li>…</ol>
      // <div class="wizard-panel">…fields of step 1…</div> … <div class="wizard-foot"> buttons with
      // data-wizard="back" / "next" / "finish" </div></div>. The shell shows one panel at a time, marks the
      // stepper done / current, hides Back on the first step and swaps Next for Finish on the last. Next and
      // Finish first check the current panel's own fields (required, pattern, min/max — native messages), then
      // opts.validate(index): return false or a message string to stay (the message is shown in the panel).
      // A done step in the stepper is clickable to go back. Every .wizard is initialised on load;
      //   pocWizard(target, { validate?(index), onStep?(index), onFinish?() }) attaches the business hooks —
      //   onFinish does the real work (create the record, navigate). pocWizard.go(t, n) / .current(t) /
      //   .reset(t) (clears the fields, back to step 1). Each step change fires 'poc:wizardstep' { index }.
      function wizState(host) { return host.__pocWiz || (host.__pocWiz = { index: 0, opts: {} }); }
      function wizPanels(host) {
        return Array.prototype.filter.call(host.querySelectorAll('.wizard-panel'), function (p) { return p.closest('.wizard') === host; });
      }
      function wizSteps(host) {
        var ol = host.querySelector('.wizard-steps');
        return ol ? Array.prototype.slice.call(ol.children) : [];
      }
      function wizClearError(host) { host.querySelectorAll('.wizard-error').forEach(function (x) { x.remove(); }); }
      function wizShow(host, n) {
        var panels = wizPanels(host);
        if (!panels.length) return;
        var st = wizState(host);
        n = Math.max(0, Math.min(n, panels.length - 1));
        st.index = n;
        panels.forEach(function (p, i) { p.classList.toggle('is-active', i === n); });
        wizSteps(host).forEach(function (li, i) {
          li.classList.toggle('done', i < n);
          li.classList.toggle('current', i === n);
          if (i === n) li.setAttribute('aria-current', 'step'); else li.removeAttribute('aria-current');
        });
        var last = n === panels.length - 1;
        host.querySelectorAll('[data-wizard="back"]').forEach(function (b) { b.hidden = n === 0; });
        host.querySelectorAll('[data-wizard="next"]').forEach(function (b) { b.hidden = last; });
        host.querySelectorAll('[data-wizard="finish"]').forEach(function (b) { b.hidden = !last; });
        wizClearError(host);
        if (typeof st.opts.onStep === 'function') st.opts.onStep(n);
        host.dispatchEvent(new CustomEvent('poc:wizardstep', { bubbles: true, detail: { index: n } }));
      }
      function wizValid(host) {
        var st = wizState(host), panel = wizPanels(host)[st.index];
        if (!panel) return true;
        wizClearError(host);
        var fields = panel.querySelectorAll('input, select, textarea');
        for (var i = 0; i < fields.length; i++) {
          if (fields[i].willValidate && !fields[i].checkValidity()) { fields[i].reportValidity(); return false; }
        }
        if (typeof st.opts.validate === 'function') {
          var verdict = st.opts.validate(st.index);
          if (verdict === false || typeof verdict === 'string') {
            var box = document.createElement('div');
            box.className = 'alert alert-danger wizard-error';
            box.setAttribute('role', 'alert');
            box.textContent = typeof verdict === 'string' ? verdict : 'Please complete this step before continuing.';
            panel.insertBefore(box, panel.firstChild);
            return false;
          }
        }
        return true;
      }
      document.addEventListener('click', function (e) {
        var btn = e.target.closest && e.target.closest('.wizard [data-wizard]');
        var host = btn && btn.closest('.wizard');
        if (host) {
          var st = wizState(host), act = btn.getAttribute('data-wizard');
          if (act === 'back') wizShow(host, st.index - 1);
          else if (act === 'next') { if (wizValid(host)) wizShow(host, st.index + 1); }
          else if (act === 'finish' && wizValid(host)) {
            if (typeof st.opts.onFinish === 'function') st.opts.onFinish();
            else if (!rtWizardFinish(host)) toast('Submitted');   // a spec POC's runtime creates the record
          }
          return;
        }
        var step = e.target.closest && e.target.closest('.wizard-steps > li.done');
        if (step) {
          var wiz = step.closest('.wizard');
          wizShow(wiz, wizSteps(wiz).indexOf(step));
        }
      });
      function pocWizard(target, opts) {
        var host = pocEl(target);
        if (!host) { console.warn('pocWizard: target not found', target); return null; }
        var st = wizState(host);
        st.opts = opts || {};
        wizShow(host, st.index);
        return host;
      }
      pocWizard.go = function (target, n) { var host = pocEl(target); if (host) wizShow(host, n); };
      pocWizard.current = function (target) { var host = pocEl(target); return host ? wizState(host).index : -1; };
      pocWizard.reset = function (target) {
        var host = pocEl(target);
        if (!host) return;
        host.querySelectorAll('form').forEach(function (f) { f.reset(); });
        host.querySelectorAll('input, select, textarea').forEach(function (f) {
          if (f.closest('form')) return;
          if (f.type === 'checkbox' || f.type === 'radio') f.checked = f.defaultChecked; else f.value = f.defaultValue || '';
        });
        wizShow(host, 0);
      };
      window.pocWizard = pocWizard;
      document.querySelectorAll('.wizard').forEach(function (w) { wizShow(w, 0); });

