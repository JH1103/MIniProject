(() => {
  const BANNER_ATTR = 'data-form-error-banner';
  const FIELD_MSG_ATTR = 'data-inline-field-error';

  const ensureBanner = (container) => {
    let banner = container.querySelector(`[${BANNER_ATTR}]`);
    if (banner) return banner;

    banner = document.createElement('div');
    banner.className = 'alert alert-danger form-error-banner mb-3';
    banner.setAttribute(BANNER_ATTR, '');
    banner.setAttribute('role', 'alert');
    banner.setAttribute('tabindex', '-1');
    banner.hidden = true;

    const summary = container.querySelector('[asp-validation-summary], .validation-summary-errors, .text-danger.mb-3');
    if (summary && summary.parentElement === container) {
      summary.insertAdjacentElement('afterend', banner);
    } else {
      container.insertBefore(banner, container.firstChild);
    }
    return banner;
  };

  const ensureFieldMessage = (field) => {
    const host = field.closest('.col-12, .col-md-6, .mb-3, .form-group, [data-inline-error-host]') || field.parentElement;
    if (!host) return null;
    let msg = host.querySelector(`[${FIELD_MSG_ATTR}]`);
    if (msg) return msg;
    msg = document.createElement('div');
    msg.className = 'text-danger small mt-1';
    msg.setAttribute(FIELD_MSG_ATTR, '');
    msg.setAttribute('role', 'alert');
    field.insertAdjacentElement('afterend', msg);
    return msg;
  };

  const show = (container, message, options = {}) => {
    if (!(container instanceof Element) || !message) return;
    const banner = ensureBanner(container);
    banner.hidden = false;
    banner.textContent = message;
    banner.focus({ preventScroll: true });
    banner.scrollIntoView({ behavior: 'smooth', block: 'nearest' });

    const field = options.field instanceof Element ? options.field : null;
    if (field) {
      field.classList.add('is-invalid');
      field.setAttribute('aria-invalid', 'true');
      const fieldMsg = ensureFieldMessage(field);
      if (fieldMsg) fieldMsg.textContent = message;
      try {
        field.focus({ preventScroll: true });
      } catch (_) { /* ignore */ }
    }
  };

  const clear = (container, field) => {
    if (!(container instanceof Element)) return;
    const banner = container.querySelector(`[${BANNER_ATTR}]`);
    if (banner) {
      banner.hidden = true;
      banner.textContent = '';
    }

    const scope = field instanceof Element ? (field.closest('.col-12, .col-md-6, .mb-3, .form-group, [data-inline-error-host]') || field.parentElement) : container;
    if (!scope) return;

    if (field instanceof Element) {
      field.classList.remove('is-invalid');
      field.removeAttribute('aria-invalid');
      const msg = scope.querySelector(`[${FIELD_MSG_ATTR}]`);
      if (msg) msg.textContent = '';
      return;
    }

    scope.querySelectorAll('.is-invalid').forEach((el) => {
      el.classList.remove('is-invalid');
      el.removeAttribute('aria-invalid');
    });
    scope.querySelectorAll(`[${FIELD_MSG_ATTR}]`).forEach((el) => {
      el.textContent = '';
    });
  };

  window.KpFormErrors = { show, clear };
})();
