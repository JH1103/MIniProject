(function () {
    const form = document.getElementById('report-filter-form');
    if (!form) return;

    const preset = document.getElementById('preset');
    const from = document.getElementById('from');
    const to = document.getElementById('to');
    const error = document.getElementById('report-filter-error');

    const iso = (d) => d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0');

    const presetRange = (value) => {
        const today = new Date();
        today.setHours(0, 0, 0, 0);
        const daysAgo = (n) => { const d = new Date(today); d.setDate(d.getDate() - n); return d; };
        switch (value) {
            case 'today': return [today, today];
            case 'last7': return [daysAgo(6), today];
            case 'last30': return [daysAgo(29), today];
            case 'thisMonth': return [new Date(today.getFullYear(), today.getMonth(), 1), today];
            case 'lastMonth': return [new Date(today.getFullYear(), today.getMonth() - 1, 1), new Date(today.getFullYear(), today.getMonth(), 0)];
            case 'thisYear': return [new Date(today.getFullYear(), 0, 1), today];
            default: return null;
        }
    };

    const showError = (message) => {
        if (!error) return;
        error.textContent = message || '';
        error.classList.toggle('d-none', !message);
    };

    const syncDates = () => {
        const value = preset.value;
        if (value === 'custom') {
            from.disabled = false;
            to.disabled = false;
            return;
        }
        const range = presetRange(value);
        if (range) {
            from.value = iso(range[0]);
            to.value = iso(range[1]);
            from.disabled = true;
            to.disabled = true;
        } else {
            from.value = '';
            to.value = '';
            from.disabled = false;
            to.disabled = false;
        }
    };

    const status = document.getElementById('report-filter-status');
    const setStatus = (message) => { if (status) status.textContent = message || ''; };

    const markCustom = () => {
        if (preset.value !== 'custom') {
            preset.value = 'custom';
            from.disabled = false;
            to.disabled = false;
        }
        showError('');
    };

    const isCustomRange = () => preset.value === 'custom' || (!preset.value && (from.value || to.value));

    // A year before 1900 is a half-typed year in a date input (e.g. 0002 while typing 2026).
    const plausibleDate = (value) => /^\d{4}-\d{2}-\d{2}$/.test(value) && Number(value.slice(0, 4)) >= 1900;

    // '' when the form can be submitted; 'incomplete' for a half-filled custom range; otherwise the validation message.
    const check = () => {
        if (!isCustomRange()) return '';
        if (!from.value || !to.value || !plausibleDate(from.value) || !plausibleDate(to.value)) return 'incomplete';
        if (from.value > to.value) return 'The From date must be on or before the To date.';
        return '';
    };

    const scrollKey = 'kp-report-filter-restore';
    const autoDelay = 400;
    let timer = null;

    const cancelAuto = () => {
        if (timer) { clearTimeout(timer); timer = null; }
    };

    const rememberPosition = () => {
        const active = document.activeElement;
        let focus = null;
        if (active && form.contains(active) && active !== document.body) {
            if (active.name === 'modules') focus = { module: active.value };
            else if (active.id) focus = { id: active.id };
        }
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
        let target = null;
        if (saved.focus && saved.focus.id) target = document.getElementById(saved.focus.id);
        else if (saved.focus && saved.focus.module) target = form.querySelector('input[name="modules"][value="' + saved.focus.module + '"]');
        if (target && !target.disabled) target.focus({ preventScroll: true });
    };

    // Apply the filter shortly after the last change; rapid changes collapse into one request.
    const scheduleApply = () => {
        cancelAuto();
        const problem = check();
        if (problem === 'incomplete') {
            showError('');
            setStatus('Choose both a From and a To date to update the report.');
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
        setStatus('Updating report...');
        timer = setTimeout(() => {
            timer = null;
            if (!check() && paramsKey(currentParams()) !== appliedKey) {
                form.requestSubmit();
            } else {
                setStatus('');
            }
        }, autoDelay);
    };

    preset.addEventListener('change', () => {
        showError('');
        syncDates();
        // Choosing "Custom" only unlocks the dates; the report updates once a complete range is entered.
        if (preset.value === 'custom') {
            cancelAuto();
            setStatus(from.value && to.value ? '' : 'Choose both a From and a To date to update the report.');
            return;
        }
        scheduleApply();
    });

    from.addEventListener('input', markCustom);
    to.addEventListener('input', markCustom);
    from.addEventListener('change', () => { markCustom(); scheduleApply(); });
    to.addEventListener('change', () => { markCustom(); scheduleApply(); });
    form.querySelectorAll('input[name="modules"]').forEach((box) => box.addEventListener('change', scheduleApply));
    const viewSelect = document.getElementById('view');
    if (viewSelect) viewSelect.addEventListener('change', scheduleApply);

    form.addEventListener('submit', (event) => {
        cancelAuto();
        const problem = check();
        if (problem) {
            event.preventDefault();
            showError(problem === 'incomplete' ? 'Choose both a From and a To date for a custom range.' : problem);
            setStatus('');
            return;
        }
        // Preset ranges are resolved on the server; keep the URL short and shareable.
        if (preset.value && preset.value !== 'custom') {
            from.disabled = true;
            to.disabled = true;
        }
        rememberPosition();
        form.classList.add('is-updating');
        form.setAttribute('aria-busy', 'true');
        setStatus('Updating report...');
    });

    window.addEventListener('pageshow', (event) => {
        // Back/forward cache: undo the "updating" state and re-enable the date inputs.
        if (!event.persisted) return;
        form.classList.remove('is-updating');
        form.removeAttribute('aria-busy');
        setStatus('');
        syncDates();
    });

    const resetLink = form.querySelector('a[href]');
    if (resetLink) resetLink.addEventListener('click', cancelAuto);

    // Export buttons: export what the form currently says, including changes not yet applied.
    const csvButton = document.getElementById('export-csv');
    const pdfButton = document.getElementById('export-pdf');
    const pdfForm = document.getElementById('export-pdf-form');
    const pendingKey = 'kp-report-pdf-pending';

    const validate = () => {
        if (preset.value === 'custom' || (!preset.value && (from.value || to.value))) {
            if (!from.value || !to.value) return 'Choose both a From and a To date for a custom range.';
            if (from.value > to.value) return 'The From date must be on or before the To date.';
        }
        return '';
    };

    const currentParams = () => {
        const params = new URLSearchParams();
        const customDates = preset.value === 'custom' || (!preset.value && (from.value || to.value));
        if (preset.value) params.set('preset', preset.value);
        if (customDates) {
            params.set('from', from.value);
            params.set('to', to.value);
        }
        form.querySelectorAll('input[name="modules"]:checked').forEach((box) => params.append('modules', box.value));
        const view = document.getElementById('view');
        if (view && view.value) params.set('view', view.value);
        return params;
    };

    const paramsKey = (params) => {
        const entries = [];
        params.forEach((value, key) => entries.push(key + '=' + value));
        return entries.sort().join('&');
    };

    const appliedKey = paramsKey(currentParams());

    const submitPdf = (params) => {
        pdfForm.querySelectorAll('input[data-export-field]').forEach((el) => el.remove());
        const add = (name, value) => {
            const input = document.createElement('input');
            input.type = 'hidden';
            input.name = name;
            input.value = value;
            input.setAttribute('data-export-field', '');
            pdfForm.appendChild(input);
        };
        params.forEach((value, key) => add(key, value));
        if (params.get('view') !== 'summary' && window.KPReportCharts) {
            const images = window.KPReportCharts.capture();
            Object.keys(images).forEach((module) => add('chartImages[' + module + ']', images[module]));
        }
        pdfForm.submit();
    };

    if (csvButton) {
        csvButton.addEventListener('click', (event) => {
            event.preventDefault();
            const message = validate();
            showError(message);
            if (message) return;
            const query = currentParams().toString();
            window.location.href = csvButton.getAttribute('data-base-href') + (query ? '?' + query : '');
        });
    }

    if (pdfButton && pdfForm) {
        pdfButton.addEventListener('click', (event) => {
            event.preventDefault();
            const message = validate();
            showError(message);
            if (message) return;
            const params = currentParams();
            if (paramsKey(params) !== appliedKey) {
                // Charts on screen belong to the applied filter: apply first, then export the matching charts.
                try { sessionStorage.setItem(pendingKey, '1'); } catch { /* storage unavailable */ }
                if (preset.value && preset.value !== 'custom') { from.disabled = true; to.disabled = true; }
                cancelAuto();
                form.submit();
                return;
            }
            submitPdf(params);
        });

        let pending = false;
        try { pending = sessionStorage.getItem(pendingKey) === '1'; sessionStorage.removeItem(pendingKey); } catch { /* ignore */ }
        if (pending) submitPdf(currentParams());
    }

    syncDates();
    if (!preset.value && !from.value && !to.value) {
        from.disabled = false;
        to.disabled = false;
    }
    restorePosition();
})();
