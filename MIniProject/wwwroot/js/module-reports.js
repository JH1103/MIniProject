(function () {
    const dataEl = document.getElementById('module-report-data');
    if (!dataEl) return;

    if (typeof Chart === 'undefined') {
        console.error('Chart.js failed to load');
        return;
    }

    const data = JSON.parse(dataEl.textContent || '{}');
    const meta = data.meta || {};
    const palette = ['#1f4d3a', '#2f7a6d', '#c4a35a', '#123528', '#7a9e8e', '#b08a3a', '#4a6b5c', '#8a6a20', '#3d5c4f', '#9b3b2f'];

    const emptyMessage = (canvasId, text) => {
        const canvas = document.getElementById(canvasId);
        const wrap = canvas && canvas.parentElement;
        if (!wrap) return;
        wrap.innerHTML = '<p class="muted mb-0 text-center py-5">' + text + '</p>';
    };

    const cssVar = (name, fallback) => {
        const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
        return value || fallback;
    };

    const themeColors = () => ({
        fg: cssVar('--chart-fg', '#14231c'),
        grid: cssVar('--chart-grid', 'rgba(20,35,28,0.06)'),
        border: cssVar('--chart-border', '#ffffff')
    });

    const charts = [];
    const applyChartTheme = (override) => {
        const colors = override || themeColors();
        Chart.defaults.color = colors.fg;
        charts.forEach((chart) => {
            // Mutate the raw config: chart.options is a resolver proxy and must not be copied or reassigned.
            const options = chart.config.options;
            const legend = options.plugins && options.plugins.legend;
            if (legend) {
                legend.labels = legend.labels || {};
                legend.labels.color = colors.fg;
            }
            if (chart.config.type === 'pie' && chart.data && chart.data.datasets) {
                chart.data.datasets.forEach((dataset) => { dataset.borderColor = colors.border; });
            }
            const scales = options.scales || {};
            Object.keys(scales).forEach((key) => {
                const scale = scales[key];
                if (!scale) return;
                scale.ticks = scale.ticks || {};
                scale.ticks.color = colors.fg;
                if (scale.grid && scale.grid.display !== false) {
                    scale.grid.color = colors.grid;
                }
            });
            chart.update('none');
        });
    };

    Chart.defaults.font.family = getComputedStyle(document.body).fontFamily || 'Manrope, sans-serif';
    Chart.defaults.color = themeColors().fg;

    const barChart = (canvasId, items, valueKey, options) => {
        if (!document.getElementById(canvasId)) return;
        if (!items || !items.length || items.every((x) => !x[valueKey])) {
            emptyMessage(canvasId, options.empty);
            return;
        }
        const horizontal = options.horizontal === true;
        charts.push(new Chart(document.getElementById(canvasId), {
            type: 'bar',
            data: {
                labels: items.map((x) => x.label),
                datasets: [{
                    label: options.label,
                    data: items.map((x) => x[valueKey]),
                    backgroundColor: options.color,
                    borderRadius: 6,
                    maxBarThickness: options.maxBar || 36
                }]
            },
            options: {
                indexAxis: horizontal ? 'y' : 'x',
                responsive: true,
                maintainAspectRatio: false,
                plugins: { legend: { display: false } },
                scales: {
                    x: horizontal
                        ? { beginAtZero: true, ticks: { precision: 0 }, grid: { color: themeColors().grid } }
                        : { grid: { display: false }, ticks: { maxRotation: 45, minRotation: 0, autoSkip: true, maxTicksLimit: 14 } },
                    y: horizontal
                        ? { grid: { display: false } }
                        : { beginAtZero: true, ticks: { precision: options.precision ?? 0 }, grid: { color: themeColors().grid } }
                }
            }
        }));
    };

    barChart('chartModule1', data.bookingsByDay, 'count', {
        label: 'Bookings',
        color: 'rgba(31, 77, 58, 0.75)',
        maxBar: 28,
        empty: meta.ranged ? 'No bookings in this date range.' : 'No bookings in this window yet.'
    });

    if (!document.getElementById('chartModule2')) {
        // Module 2 chart not shown.
    } else if (!data.facilityUsage || !data.facilityUsage.length) {
        emptyMessage('chartModule2', meta.ranged ? 'No facility usage in this date range.' : 'No facility usage in this window yet.');
    } else {
        charts.push(new Chart(document.getElementById('chartModule2'), {
            type: 'pie',
            data: {
                labels: data.facilityUsage.map((x) => x.label),
                datasets: [{
                    data: data.facilityUsage.map((x) => x.count),
                    backgroundColor: data.facilityUsage.map((_, i) => palette[i % palette.length]),
                    borderWidth: 1,
                    borderColor: themeColors().border
                }]
            },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                plugins: { legend: { position: 'bottom' } }
            }
        }));
    }

    barChart('chartModule3', data.membersByPlan, 'count', {
        label: 'Active subscriptions',
        color: 'rgba(47, 122, 109, 0.8)',
        empty: 'No active subscriptions yet.'
    });

    barChart('chartModule4', data.checkInsByStaff, 'count', {
        label: 'Check-ins',
        color: 'rgba(196, 163, 90, 0.85)',
        horizontal: true,
        empty: meta.ranged ? 'No member check-ins in this date range.' : 'No member check-ins in this window yet.'
    });

    barChart('chartModule5', data.revenueByMonth, 'amount', {
        label: 'Revenue (MYR)',
        color: 'rgba(31, 77, 58, 0.8)',
        precision: 2,
        maxBar: 56,
        empty: meta.ranged ? 'No completed payments in this date range.' : 'No completed payments in the last 6 months.'
    });

    applyChartTheme();
    window.addEventListener('kp-themechange', () => applyChartTheme());

    // PNG captures (light theme, white background) for the PDF export, keyed by module number.
    window.KPReportCharts = {
        capture: () => {
            const images = {};
            // Jump any entry animation to its final frame so captures are never half-drawn.
            charts.forEach((chart) => {
                chart.options.animation = false;
                chart.stop();
            });
            applyChartTheme({ fg: '#14231c', grid: 'rgba(20,35,28,0.12)', border: '#ffffff' });
            try {
                charts.forEach((chart) => {
                    chart.render();
                    const match = /^chartModule(\d)$/.exec(chart.canvas.id);
                    if (!match) return;
                    const source = chart.canvas;
                    const flat = document.createElement('canvas');
                    flat.width = source.width;
                    flat.height = source.height;
                    const ctx = flat.getContext('2d');
                    ctx.fillStyle = '#ffffff';
                    ctx.fillRect(0, 0, flat.width, flat.height);
                    ctx.drawImage(source, 0, 0);
                    images[match[1]] = flat.toDataURL('image/png');
                });
            } finally {
                applyChartTheme();
            }
            return images;
        }
    };

    const redrawCharts = () => {
        charts.forEach((chart) => {
            chart.resize();
            chart.update('none');
        });
    };
    // Print is always dark-on-white, whatever the on-screen theme.
    const printColors = { fg: '#000000', grid: 'rgba(0,0,0,0.15)', border: '#ffffff' };
    const setPrintMode = (printing) => {
        applyChartTheme(printing ? printColors : undefined);
        redrawCharts();
    };
    window.addEventListener('beforeprint', () => setPrintMode(true));
    window.addEventListener('afterprint', () => setPrintMode(false));
    if (window.matchMedia) {
        const printQuery = window.matchMedia('print');
        const onChange = (e) => setPrintMode(e.matches);
        if (printQuery.addEventListener) printQuery.addEventListener('change', onChange);
    }
})();
