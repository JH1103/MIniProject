(function () {
    const form = document.getElementById('staff-activity-filter-form');
    if (!form) return;

    const from = document.getElementById('FromDate');
    const to = document.getElementById('ToDate');
    const staff = document.getElementById('StaffUserId');
    const action = document.getElementById('ActionType');
    const member = document.getElementById('MemberQuery');
    const error = document.getElementById('staff-activity-filter-error');
    const status = document.getElementById('staff-activity-filter-status');
    const exportButton = document.getElementById('export-staff-activity-pdf');
    const fieldNames = ['FromDate', 'ToDate', 'StaffUserId', 'MemberQuery', 'ActionType'];

    const showError = (message) => {
        if (!error) return;
        error.textContent = message || '';
        error.classList.toggle('d-none', !message);
    };
    const setStatus = (message) => { if (status) status.textContent = message || ''; };
    const value = (name) => (form.elements[name] ? form.elements[name].value : '');

    // A year before 1900 is a half-typed year in a date input (e.g. 0002 while typing 2026).
    const plausibleDate = (v) => /^\d{4}-\d{2}-\d{2}$/.test(v) && Number(v.slice(0, 4)) >= 1900;

    // '' when the form can be submitted; 'incomplete' for a half-filled range; otherwise the validation message.
    const check = () => {
        if (!from.value && !to.value) return '';
        if (!from.value || !to.value || !plausibleDate(from.value) || !plausibleDate(to.value)) return 'incomplete';
        if (from.value > to.value) return 'The From date must be on or before the To date.';
        return '';
    };

    const currentParams = () => {
        const params = new URLSearchParams();
        fieldNames.forEach((name) => {
            const v = value(name).trim();
            if (v) params.set(name, v);
        });
        return params;
    };

    const paramsKey = (params) => {
        const entries = [];
        params.forEach((v, k) => entries.push(k + '=' + v));
        return entries.sort().join('&');
    };

    const appliedKey = paramsKey(currentParams());

    const scrollKey = 'kp-staff-activity-filter-restore';
    const autoDelay = 400;
    const incompleteMessage = 'Choose both a From and a To date to update the activity log.';
    let timer = null;

    const cancelAuto = () => {
        if (timer) { clearTimeout(timer); timer = null; }
    };

    const rememberPosition = () => {
        const active = document.activeElement;
        const focus = active && form.contains(active) && active !== document.body && active.id
            ? { id: active.id }
            : null;
        try {
            sessionStorage.setItem(scrollKey, JSON.stringify({ y: window.scrollY, focus, path: location.pathname, at: Date.now() }));
        } catch { /* storage unavailable */ }
    };

    const restorePosition = () => {
        let saved = null;
        try {
            saved = JSON.parse(sessionStorage.getItem(scrollKey) || 'null');
            sessionStorage.removeItem(scrollKey);
        } catch { saved = null; }
        if (!saved || saved.path !== location.pathname || Date.now() - saved.at > 30000) return;
        if (typeof saved.y === 'number') window.scrollTo({ top: saved.y, left: 0, behavior: 'instant' });
        const target = saved.focus && saved.focus.id ? document.getElementById(saved.focus.id) : null;
        if (target && form.contains(target) && !target.disabled) {
            target.focus({ preventScroll: true });
            if (target === member && typeof member.setSelectionRange === 'function') {
                const end = member.value.length;
                member.setSelectionRange(end, end);
            }
        }
    };

    // Apply the filter shortly after the last change; rapid changes collapse into one request.
    const scheduleApply = () => {
        cancelAuto();
        const problem = check();
        if (problem === 'incomplete') {
            showError('');
            setStatus(incompleteMessage);
            return;
        }
        if (problem) {
            showError(problem);
            setStatus('');
            return;
        }
        showError('');
        if (paramsKey(currentParams()) === appliedKey) {
            setStatus('');
            return;
        }
        setStatus('Updating...');
        timer = setTimeout(() => {
            timer = null;
            if (!check() && paramsKey(currentParams()) !== appliedKey) {
                form.requestSubmit();
            } else {
                setStatus('');
            }
        }, autoDelay);
    };

    [from, to].forEach((input) => {
        input.addEventListener('input', () => showError(''));
        input.addEventListener('change', scheduleApply);
    });
    [staff, action].forEach((select) => select.addEventListener('change', scheduleApply));
    member.addEventListener('input', scheduleApply);

    form.addEventListener('submit', (event) => {
        cancelAuto();
        const problem = check();
        if (problem) {
            event.preventDefault();
            showError(problem === 'incomplete' ? incompleteMessage : problem);
            setStatus('');
            return;
        }
        showError('');
        rememberPosition();
        form.classList.add('is-updating');
        form.setAttribute('aria-busy', 'true');
        setStatus('Updating...');
    });

    window.addEventListener('pageshow', (event) => {
        // Back/forward cache: undo the "updating" state.
        if (!event.persisted) return;
        form.classList.remove('is-updating');
        form.removeAttribute('aria-busy');
        setStatus('');
    });

    const resetLink = form.querySelector('a[data-filter-reset]');
    if (resetLink) resetLink.addEventListener('click', cancelAuto);

    // Export what the filter form currently says, including changes not yet applied.
    if (exportButton) {
        exportButton.addEventListener('click', (event) => {
            const problem = check();
            if (problem) {
                event.preventDefault();
                showError(problem === 'incomplete' ? incompleteMessage : problem);
                return;
            }
            showError('');
            const params = currentParams().toString();
            const base = exportButton.getAttribute('href').split('?')[0];
            exportButton.setAttribute('href', params ? base + '?' + params : base);
        });
    }

    restorePosition();
})();
