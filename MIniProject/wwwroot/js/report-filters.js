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

    syncDates();
    if (!preset.value && !from.value && !to.value) {
        from.disabled = false;
        to.disabled = false;
    }
})();
