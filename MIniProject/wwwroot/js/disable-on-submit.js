(() => {
  const ATTR = 'data-disable-on-submit';
  const BUSY = 'data-submit-busy';
  const DEFAULT_LABEL = 'Processing…';

  const isProtectedForm = (form) =>
    form instanceof HTMLFormElement &&
    (form.hasAttribute(ATTR) || Boolean(form.querySelector(`[${ATTR}]`)));

  const needsConfirm = (form, submitter) => {
    if (form.getAttribute('data-confirm-accepted') === 'true') return false;
    if (form.hasAttribute('data-confirm') || form.hasAttribute('data-confirm-message')) return true;
    if (submitter instanceof Element &&
        (submitter.hasAttribute('data-confirm') || submitter.hasAttribute('data-confirm-message'))) {
      return true;
    }
    return false;
  };

  const setButtonLabel = (btn, label) => {
    if (btn.tagName === 'INPUT') {
      if (!btn.dataset.originalLabel) btn.dataset.originalLabel = btn.value;
      btn.value = label;
      return;
    }
    if (!btn.dataset.originalLabel) btn.dataset.originalLabel = btn.textContent || '';
    btn.textContent = label;
  };

  const markBusy = (form, submitter) => {
    if (form.getAttribute(BUSY) === 'true') return false;
    form.setAttribute(BUSY, 'true');

    const processingLabel =
      (form.getAttribute('data-processing-label') || '').trim() || DEFAULT_LABEL;

    const buttons = form.querySelectorAll(
      'button[type="submit"], button:not([type]), input[type="submit"]'
    );
    buttons.forEach((btn) => {
      if (!(btn instanceof HTMLButtonElement || btn instanceof HTMLInputElement)) return;
      btn.disabled = true;
      btn.setAttribute('aria-busy', 'true');
      btn.classList.add('is-processing');
      const isPrimary =
        (submitter && btn === submitter) ||
        (!submitter && (btn.getAttribute('type') === 'submit' || btn.tagName === 'INPUT'));
      if (isPrimary) {
        setButtonLabel(btn, processingLabel);
      }
    });
    return true;
  };

  document.addEventListener(
    'submit',
    (event) => {
      const form = event.target;
      if (!isProtectedForm(form)) return;

      const submitter = event.submitter instanceof HTMLElement ? event.submitter : null;

      // confirm-dialog.js handles the first attempt (capture + stopPropagation).
      // Only lock the form once the user has accepted (or no confirm is needed).
      if (needsConfirm(form, submitter)) return;

      if (form.getAttribute(BUSY) === 'true') {
        event.preventDefault();
        event.stopPropagation();
        return;
      }

      markBusy(form, submitter);
    },
    false
  );

  // Extra guard: ignore further clicks on a busy submit control.
  document.addEventListener(
    'click',
    (event) => {
      const target = event.target;
      if (!(target instanceof Element)) return;
      const button = target.closest('button, input[type="submit"]');
      if (!(button instanceof HTMLElement)) return;
      const form = button.closest('form');
      if (!isProtectedForm(form)) return;
      if (form.getAttribute(BUSY) === 'true') {
        event.preventDefault();
        event.stopPropagation();
      }
    },
    true
  );
})();
