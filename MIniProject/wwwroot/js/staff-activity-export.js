(function () {
    const form = document.getElementById('staff-activity-filter-form');
    const button = document.getElementById('export-staff-activity-pdf');
    if (!form || !button) return;

    // Export what the filter form currently says, including changes not yet applied with "Apply".
    button.addEventListener('click', (event) => {
        const value = (name) => (form.elements[name] ? form.elements[name].value : '');
        const from = value('FromDate');
        const to = value('ToDate');
        if (from && to && from > to) {
            event.preventDefault();
            window.alert('The From date must be on or before the To date.');
            return;
        }

        const params = new URLSearchParams();
        ['FromDate', 'ToDate', 'StaffUserId', 'MemberQuery', 'ActionType'].forEach((name) => {
            const v = value(name).trim();
            if (v) params.set(name, v);
        });
        const base = button.getAttribute('href').split('?')[0];
        button.setAttribute('href', params.toString() ? base + '?' + params.toString() : base);
    });
})();
