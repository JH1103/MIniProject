(() => {
  const switcher = document.getElementById('staff-ops-switcher');
  const tabs = Array.from(document.querySelectorAll('[data-staff-op-tab]'));
  const panels = Array.from(document.querySelectorAll('[data-staff-op]'));
  if (!switcher || !tabs.length || !panels.length) return;

  const knownOps = new Set(panels.map((panel) => panel.getAttribute('data-staff-op')));
  const aliases = {
    'staff-checkin': 'clearance',
    'op-clearance': 'clearance',
    'op-approvals': 'approvals',
    'op-timeline': 'timeline',
    'op-facilities': 'facilities',
    'staff-dashboard': 'timeline',
    clearance: 'clearance',
    approvals: 'approvals',
    timeline: 'timeline',
    facilities: 'facilities'
  };

  const tabFor = (op) => tabs.find((tab) => tab.getAttribute('data-staff-op-tab') === op);

  panels.forEach((panel) => {
    const op = panel.getAttribute('data-staff-op');
    const tab = tabFor(op);
    panel.setAttribute('role', 'tabpanel');
    if (tab) panel.setAttribute('aria-labelledby', tab.id);
  });

  const resolveOp = (raw) => {
    if (!raw) return null;
    const key = String(raw).replace(/^#/, '').trim().toLowerCase();
    const mapped = aliases[key] || key;
    return knownOps.has(mapped) && tabFor(mapped) ? mapped : null;
  };

  const stopCameraIfNeeded = () => {
    const stopBtn = document.getElementById('qrStopBtn');
    if (stopBtn && !stopBtn.hidden) {
      stopBtn.click();
    }
  };

  let current = null;

  const showOp = (rawOp, { updateHash = true, focus = false } = {}) => {
    const op = resolveOp(rawOp) || resolveOp(switcher.dataset.initialOp) || 'clearance';
    const previous = current;
    current = op;

    panels.forEach((panel) => {
      const match = panel.getAttribute('data-staff-op') === op;
      panel.hidden = !match;
      panel.setAttribute('aria-hidden', match ? 'false' : 'true');
    });

    tabs.forEach((tab) => {
      const active = tab.getAttribute('data-staff-op-tab') === op;
      tab.classList.toggle('is-active', active);
      tab.setAttribute('aria-selected', active ? 'true' : 'false');
      tab.tabIndex = active ? 0 : -1;
      if (active && focus) tab.focus();
    });

    if (previous === 'clearance' && op !== 'clearance') {
      stopCameraIfNeeded();
    }

    if (updateHash) {
      const nextHash = `#op-${op}`;
      if (location.hash !== nextHash) {
        history.replaceState(null, '', `${location.pathname}${location.search}${nextHash}`);
      }
    }

    if (location.hash) {
      switcher.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
    }

    document.dispatchEvent(new CustomEvent('staff-ops:change', { detail: { op } }));
  };

  tabs.forEach((tab, index) => {
    tab.addEventListener('click', () => showOp(tab.getAttribute('data-staff-op-tab')));

    tab.addEventListener('keydown', (event) => {
      let target = null;
      switch (event.key) {
        case 'ArrowRight':
        case 'ArrowDown':
          target = tabs[(index + 1) % tabs.length];
          break;
        case 'ArrowLeft':
        case 'ArrowUp':
          target = tabs[(index - 1 + tabs.length) % tabs.length];
          break;
        case 'Home':
          target = tabs[0];
          break;
        case 'End':
          target = tabs[tabs.length - 1];
          break;
        default:
          return;
      }
      event.preventDefault();
      showOp(target.getAttribute('data-staff-op-tab'), { focus: true });
    });
  });

  window.addEventListener('hashchange', () => {
    const fromHash = resolveOp(location.hash);
    if (fromHash) showOp(fromHash, { updateHash: false });
  });

  const fromHash = resolveOp(location.hash);
  const fromData = resolveOp(switcher.dataset.initialOp);
  showOp(fromHash || fromData || 'clearance', { updateHash: Boolean(fromHash || fromData) });
})();
