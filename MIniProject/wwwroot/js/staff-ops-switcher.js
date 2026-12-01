(() => {
  const select = document.getElementById('staffOpsSelect');
  const panels = Array.from(document.querySelectorAll('[data-staff-op]'));
  if (!select || !panels.length) return;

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

  const resolveOp = (raw) => {
    if (!raw) return null;
    const key = String(raw).replace(/^#/, '').trim().toLowerCase();
    const mapped = aliases[key] || key;
    return knownOps.has(mapped) ? mapped : null;
  };

  const stopCameraIfNeeded = () => {
    const stopBtn = document.getElementById('qrStopBtn');
    if (stopBtn && !stopBtn.hidden) {
      stopBtn.click();
    }
  };

  const showOp = (rawOp, { updateHash = true } = {}) => {
    const op = resolveOp(rawOp) || resolveOp(select.dataset.initialOp) || 'clearance';
    const previous = select.value;

    panels.forEach((panel) => {
      const match = panel.getAttribute('data-staff-op') === op;
      panel.hidden = !match;
      panel.setAttribute('aria-hidden', match ? 'false' : 'true');
    });

    if (select.value !== op) {
      select.value = op;
    }

    if (previous === 'clearance' && op !== 'clearance') {
      stopCameraIfNeeded();
    }

    if (updateHash) {
      const nextHash = `#op-${op}`;
      if (location.hash !== nextHash) {
        history.replaceState(null, '', `${location.pathname}${location.search}${nextHash}`);
      }
    }

    const switcher = document.getElementById('staff-ops-switcher');
    if (switcher && location.hash) {
      switcher.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
    }

    document.dispatchEvent(new CustomEvent('staff-ops:change', { detail: { op } }));
  };

  select.addEventListener('change', () => showOp(select.value));

  window.addEventListener('hashchange', () => {
    const fromHash = resolveOp(location.hash);
    if (fromHash) showOp(fromHash, { updateHash: false });
  });

  const fromHash = resolveOp(location.hash);
  const fromData = resolveOp(select.dataset.initialOp);
  showOp(fromHash || fromData || 'clearance', { updateHash: Boolean(fromHash || fromData) });
})();
