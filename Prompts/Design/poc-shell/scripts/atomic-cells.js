      // ---- Atomic table values never wrap ----
      // A squeezed table lets the browser break "JD-0013" or "2024-04-01" at the hyphen. CSS cannot tell
      // a single value from prose, so a cell whose text is ONE token (no whitespace, <= 24 chars — a code,
      // a date, an amount) gets text-nowrap; multi-word cells still wrap. Page scripts re-render rows by
      // innerHTML, so new cells are picked up by observing the page (childList only: the class we add is
      // an attribute change and does not re-trigger it).
      var atomicQueued = false;
      function markAtomicCells() {
        atomicQueued = false;
        document.querySelectorAll('.page td:not([data-atomic])').forEach(function (td) {
          td.setAttribute('data-atomic', '');
          var s = td.textContent.trim();
          if (s && s.length <= 24 && !/\s/.test(s)) td.classList.add('text-nowrap');
        });
      }
      markAtomicCells();
      var pageEl = document.querySelector('.page');
      if (pageEl && window.MutationObserver) {
        new MutationObserver(function () {
          if (atomicQueued) return;
          atomicQueued = true;
          window.requestAnimationFrame(markAtomicCells);
        }).observe(pageEl, { childList: true, subtree: true });
      }

