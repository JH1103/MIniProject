(() => {
  const ATTR = 'data-confirm';
  const MSG_ATTR = 'data-confirm-message';
  const TITLE_ATTR = 'data-confirm-title';
  const LABEL_ATTR = 'data-confirm-label';
  const ACCEPTED = 'data-confirm-accepted';

  const defaults = {
    title: 'Please confirm',
    message: 'Are you sure you want to continue? This cannot be undone.',
    confirmLabel: 'Confirm',
    cancelLabel: 'Cancel'
  };

  let overlay = null;
  let dialog = null;
  let titleEl = null;
  let messageEl = null;
  let confirmBtn = null;
  let cancelBtn = null;
  let previouslyFocused = null;
  let pendingResolve = null;
  let focusables = [];

  const isConfirmSource = (el) =>
    el instanceof Element && (el.hasAttribute(ATTR) || el.hasAttribute(MSG_ATTR));

  const readConfig = (el) => ({
    title: (el.getAttribute(TITLE_ATTR) || '').trim() || defaults.title,
    message: (el.getAttribute(MSG_ATTR) || el.getAttribute(ATTR) || '').trim() || defaults.message,
    confirmLabel: (el.getAttribute(LABEL_ATTR) || '').trim() || defaults.confirmLabel,
    cancelLabel: defaults.cancelLabel
  });

  const ensureDom = () => {
    if (overlay) return;

    overlay = document.createElement('div');
    overlay.className = 'kp-confirm';
    overlay.setAttribute('hidden', '');
    overlay.innerHTML = `
      <div class="kp-confirm__backdrop" data-kp-confirm-dismiss></div>
      <div class="kp-confirm__dialog" role="alertdialog" aria-modal="true" aria-labelledby="kp-confirm-title" aria-describedby="kp-confirm-message" tabindex="-1">
        <h2 class="kp-confirm__title" id="kp-confirm-title"></h2>
        <p class="kp-confirm__message" id="kp-confirm-message"></p>
        <div class="kp-confirm__actions">
          <button type="button" class="btn btn-ghost kp-confirm__cancel" data-kp-confirm-dismiss>Cancel</button>
          <button type="button" class="btn btn-primary kp-confirm__confirm">Confirm</button>
        </div>
      </div>
    `;

    document.body.appendChild(overlay);

    dialog = overlay.querySelector('.kp-confirm__dialog');
    titleEl = overlay.querySelector('#kp-confirm-title');
    messageEl = overlay.querySelector('#kp-confirm-message');
    confirmBtn = overlay.querySelector('.kp-confirm__confirm');
    cancelBtn = overlay.querySelector('.kp-confirm__cancel');

    overlay.addEventListener('click', (event) => {
      const target = event.target;
      if (!(target instanceof Element)) return;
      if (target.closest('[data-kp-confirm-dismiss]')) {
        close(false);
      }
    });

    confirmBtn.addEventListener('click', () => close(true));
  };

  const getFocusable = () => {
    if (!dialog) return [];
    return Array.from(
      dialog.querySelectorAll('button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])')
    ).filter((el) => el instanceof HTMLElement && !el.hasAttribute('disabled') && el.offsetParent !== null);
  };

  const trapFocus = (event) => {
    if (!overlay || overlay.hasAttribute('hidden') || event.key !== 'Tab') return;
    focusables = getFocusable();
    if (focusables.length === 0) {
      event.preventDefault();
      dialog?.focus();
      return;
    }
    const first = focusables[0];
    const last = focusables[focusables.length - 1];
    if (event.shiftKey && document.activeElement === first) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault();
      first.focus();
    }
  };

  const onKeyDown = (event) => {
    if (!overlay || overlay.hasAttribute('hidden')) return;

    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      close(false);
      return;
    }

    if (event.key === 'Enter') {
      const active = document.activeElement;
      if (active === cancelBtn || (active instanceof HTMLElement && active.hasAttribute('data-kp-confirm-dismiss'))) {
        return;
      }
      if (active === confirmBtn || active === dialog || active === overlay) {
        event.preventDefault();
        close(true);
      }
      return;
    }

    trapFocus(event);
  };

  const open = (config) => {
    ensureDom();
    return new Promise((resolve) => {
      if (pendingResolve) {
        pendingResolve(false);
        pendingResolve = null;
      }
      pendingResolve = resolve;
      previouslyFocused = document.activeElement instanceof HTMLElement ? document.activeElement : null;

      titleEl.textContent = config.title;
      messageEl.textContent = config.message;
      confirmBtn.textContent = config.confirmLabel;
      cancelBtn.textContent = config.cancelLabel;

      overlay.removeAttribute('hidden');
      document.body.classList.add('kp-confirm-open');
      document.addEventListener('keydown', onKeyDown, true);

      window.requestAnimationFrame(() => {
        confirmBtn.focus();
      });
    });
  };

  const close = (confirmed) => {
    if (!overlay || overlay.hasAttribute('hidden')) return;
    overlay.setAttribute('hidden', '');
    document.body.classList.remove('kp-confirm-open');
    document.removeEventListener('keydown', onKeyDown, true);

    const resolve = pendingResolve;
    pendingResolve = null;
    if (previouslyFocused && document.contains(previouslyFocused)) {
      previouslyFocused.focus();
    }
    previouslyFocused = null;
    if (resolve) resolve(Boolean(confirmed));
  };

  const confirmWithFallback = async (config) => {
    try {
      ensureDom();
      return await open(config);
    } catch (_) {
      return window.confirm(`${config.title}\n\n${config.message}`);
    }
  };

  const findSource = (form, submitter) => {
    if (submitter && isConfirmSource(submitter)) return submitter;
    if (isConfirmSource(form)) return form;
    return null;
  };

  document.addEventListener(
    'submit',
    (event) => {
      const form = event.target;
      if (!(form instanceof HTMLFormElement)) return;
      if (form.getAttribute(ACCEPTED) === 'true') {
        form.removeAttribute(ACCEPTED);
        return;
      }

      const submitter = event.submitter instanceof HTMLElement ? event.submitter : null;
      const source = findSource(form, submitter);
      if (!source) return;

      event.preventDefault();
      event.stopPropagation();

      const config = readConfig(source);
      confirmWithFallback(config).then((ok) => {
        if (!ok) return;
        form.setAttribute(ACCEPTED, 'true');
        if (typeof form.requestSubmit === 'function') {
          form.requestSubmit(submitter || undefined);
        } else {
          HTMLFormElement.prototype.submit.call(form);
        }
      });
    },
    true
  );

  // Buttons outside a form (or with form= attribute) that carry confirm attrs.
  document.addEventListener(
    'click',
    (event) => {
      const target = event.target;
      if (!(target instanceof Element)) return;
      const button = target.closest(`button[${MSG_ATTR}], button[${ATTR}], input[type="submit"][${MSG_ATTR}], input[type="submit"][${ATTR}]`);
      if (!(button instanceof HTMLElement)) return;
      if (button.closest('form')) return; // form submit handler covers these

      const formId = button.getAttribute('form');
      const form = formId ? document.getElementById(formId) : null;
      if (!(form instanceof HTMLFormElement)) return;
      if (form.getAttribute(ACCEPTED) === 'true') return;

      event.preventDefault();
      event.stopPropagation();

      const config = readConfig(button);
      confirmWithFallback(config).then((ok) => {
        if (!ok) return;
        form.setAttribute(ACCEPTED, 'true');
        if (typeof form.requestSubmit === 'function') {
          form.requestSubmit(button);
        } else {
          HTMLFormElement.prototype.submit.call(form);
        }
      });
    },
    true
  );
})();
