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

    preset.addEventListener('change', () => { showError(''); syncDates(); });

    const markCustom = () => {
        if (preset.value !== 'custom') {
            preset.value = 'custom';
            from.disabled = false;
            to.disabled = false;
        }
        showError('');
    };
    from.addEventListener('input', markCustom);
    to.addEventListener('input', markCustom);

    form.addEventListener('submit', (event) => {
        if (preset.value === 'custom' || (!preset.value && (from.value || to.value))) {
            if (!from.value || !to.value) {
                event.preventDefault();
                showError('Choose both a From and a To date for a custom range.');
                return;
            }
            if (from.value > to.value) {
                event.preventDefault();
                showError('The From date must be on or before the To date.');
                return;
            }
        }
        // Preset ranges are resolved on the server; keep the URL short and shareable.
        if (preset.value && preset.value !== 'custom') {
            from.disabled = true;
            to.disabled = true;
        }
    });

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
})();
