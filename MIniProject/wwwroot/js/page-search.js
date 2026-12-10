(function () {
  'use strict';

  var root = document.querySelector('[data-page-search]');
  if (!root) return;

  // Admin governance keeps its dedicated script when present.
  if (document.querySelector('[data-admin-search]') && !root.hasAttribute('data-page-search-owned')) {
    return;
  }

  var filterRoot = document.querySelector('[data-admin-filters]');
  var scope = document.querySelector('[data-page-search-scope], [data-admin-search-scope]');
  var input = root.querySelector('[data-page-search-input], input[type="search"]');
  var clearBtn = root.querySelector('[data-page-search-clear], [data-admin-search-clear]');
  var statusEl = root.querySelector('[data-page-search-status], [data-admin-search-status]');
  var resultsEl = root.querySelector('[data-page-search-results]');
  var emptyEl = document.querySelector('[data-page-search-empty], [data-admin-search-empty]');
  var emptyTextEl = emptyEl
    ? emptyEl.querySelector('[data-page-search-empty-text], [data-admin-search-empty-text]')
    : null;

  var mode = (root.getAttribute('data-page-search-mode') || 'auto').toLowerCase();
  var SEARCH_KEY = 'kp-page-search:' + (location.pathname || '/');
  var DEBOUNCE_MS = 200;
  var MAX_LEN = 80;
  var debounceTimer = null;
  var abortController = null;

  var filterControls = filterRoot
    ? Array.prototype.slice.call(filterRoot.querySelectorAll('[data-admin-filter]'))
    : [];
  var clearFiltersBtn = filterRoot
    ? filterRoot.querySelector('[data-admin-filters-clear]')
    : null;
  var filterCountEl = filterRoot
    ? filterRoot.querySelector('[data-admin-filters-count]')
    : null;

  var ATTR_BY_FILTER = {
    category: 'data-category',
    facilityStatus: 'data-facility-status',
    active: 'data-active',
    catalogStatus: 'data-catalog-status',
    plan: 'data-plan',
    subStatus: 'data-sub-status',
    memberStatus: 'data-member-status',
    bookingStatus: 'data-booking-status',
    facility: 'data-facility',
    dateFrom: 'data-date',
    dateTo: 'data-date',
    invoiceStatus: 'data-invoice-status',
    invoiceType: 'data-invoice-type',
    refundStatus: 'data-refund-status',
    action: 'data-action',
    actor: 'data-actor'
  };

  function getItems() {
    if (!scope) return [];
    return Array.prototype.slice.call(
      scope.querySelectorAll('[data-page-search-item], [data-admin-search-item]')
    );
  }

  function itemText(el) {
    return (el.getAttribute('data-page-search-text') || el.textContent || '')
      .replace(/\s+/g, ' ')
      .trim()
      .toLowerCase();
  }

  function setStatus(message, isError) {
    if (!statusEl) return;
    statusEl.textContent = message || '';
    statusEl.classList.toggle('page-search__status--error', !!isError && !!message);
    statusEl.setAttribute('role', isError && message ? 'alert' : 'status');
  }

  function syncSearchClear(query) {
    if (!clearBtn) return;
    clearBtn.hidden = !query;
  }

  function hideResults() {
    if (!resultsEl) return;
    resultsEl.hidden = true;
    resultsEl.innerHTML = '';
  }

  function appendBookingReturnUrl(url) {
    if (!url || url.indexOf('/Bookings/Details') === -1 || url.indexOf('returnUrl=') !== -1) {
      return url;
    }
    // Preserve the page the search was run from (path + query + hash when present).
    var returnUrl = location.pathname + location.search + location.hash;
    if (!returnUrl || returnUrl.charAt(0) !== '/') {
      return url;
    }
    var sep = url.indexOf('?') >= 0 ? '&' : '?';
    return url + sep + 'returnUrl=' + encodeURIComponent(returnUrl);
  }

  function renderResults(items) {
    if (!resultsEl) return;
    if (!items || !items.length) {
      hideResults();
      return;
    }
    var html = '<ul class="page-search-results__list">';
    items.forEach(function (item, index) {
      var title = escapeHtml(item.title || item.Title || '');
      var subtitle = escapeHtml(item.subtitle || item.Subtitle || '');
      var url = escapeAttr(appendBookingReturnUrl(item.url || item.Url || '#'));
      var kind = escapeHtml(item.kind || item.Kind || '');
      html +=
        '<li role="option">' +
        '<a class="page-search-results__link" href="' + url + '" data-page-search-hit tabindex="' + (index === 0 ? '0' : '-1') + '">' +
        '<span class="page-search-results__title">' + title + '</span>' +
        (kind ? '<span class="page-search-results__kind">' + kind + '</span>' : '') +
        (subtitle ? '<span class="page-search-results__subtitle">' + subtitle + '</span>' : '') +
        '</a></li>';
    });
    html += '</ul>';
    resultsEl.innerHTML = html;
    resultsEl.hidden = false;
  }

  function escapeHtml(value) {
    return String(value)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function escapeAttr(value) {
    return escapeHtml(value).replace(/'/g, '&#39;');
  }

  function validateQuery(raw) {
    var query = (raw || '').trim();
    if (!query) return { ok: true, query: '', error: null };
    if (query.length > MAX_LEN) {
      return {
        ok: false,
        query: query,
        error: 'Invalid search: query is too long (max ' + MAX_LEN + ' characters).'
      };
    }
    if (!/[A-Za-z0-9]/.test(query)) {
      return {
        ok: false,
        query: query,
        error: 'Invalid search: enter letters, numbers, or an ID like B0001.'
      };
    }
    return { ok: true, query: query, error: null };
  }

  function readFilters() {
    var state = {};
    filterControls.forEach(function (control) {
      var key = control.getAttribute('data-admin-filter');
      if (!key) return;
      var value = (control.value || '').trim();
      if (value) state[key] = value;
    });
    return state;
  }

  function activeFilterCount(state) {
    return Object.keys(state).length;
  }

  function writeFilterCount(count) {
    if (!filterCountEl) return;
    if (count <= 0) {
      filterCountEl.textContent = '';
      filterCountEl.hidden = true;
      return;
    }
    filterCountEl.hidden = false;
    filterCountEl.textContent = count === 1 ? '1 filter active' : count + ' filters active';
  }

  function syncClearFilters(count) {
    if (!clearFiltersBtn) return;
    clearFiltersBtn.disabled = count === 0;
    clearFiltersBtn.setAttribute('aria-disabled', count === 0 ? 'true' : 'false');
  }

  function matchesKindFilter(item, filters, kind, keys) {
    var itemKind = (item.getAttribute('data-admin-kind') || '').toLowerCase();
    var applies = keys.some(function (key) { return !!filters[key]; });
    if (!applies) return true;
    if (itemKind !== kind) return true;

    for (var i = 0; i < keys.length; i += 1) {
      var key = keys[i];
      var wanted = filters[key];
      if (!wanted) continue;

      if (key === 'dateFrom' || key === 'dateTo') {
        var dateValue = item.getAttribute('data-date') || '';
        if (!dateValue) return false;
        if (key === 'dateFrom' && dateValue < wanted) return false;
        if (key === 'dateTo' && dateValue > wanted) return false;
        continue;
      }

      var attrName = ATTR_BY_FILTER[key];
      if (!attrName) continue;
      var actual = item.getAttribute(attrName);
      if (actual == null || actual === '') return false;
      if (String(actual).toLowerCase() !== String(wanted).toLowerCase()) return false;
    }
    return true;
  }

  function matchesFilters(item, filters) {
    if (!activeFilterCount(filters)) return true;
    if (!matchesKindFilter(item, filters, 'facility', ['category', 'facilityStatus', 'active'])) return false;
    if (!matchesKindFilter(item, filters, 'equipment', ['catalogStatus'])) return false;
    if (!matchesKindFilter(item, filters, 'plan', ['plan'])) return false;
    if (!matchesKindFilter(item, filters, 'subscription', ['plan', 'subStatus', 'memberStatus'])) return false;
    if (!matchesKindFilter(item, filters, 'member', ['memberStatus'])) return false;
    if (!matchesKindFilter(item, filters, 'booking', ['bookingStatus', 'facility', 'dateFrom', 'dateTo'])) return false;
    if (!matchesKindFilter(item, filters, 'invoice', ['invoiceStatus', 'invoiceType'])) return false;
    if (!matchesKindFilter(item, filters, 'refund', ['refundStatus'])) return false;
    if (!matchesKindFilter(item, filters, 'audit', ['action', 'actor', 'dateFrom', 'dateTo'])) return false;
    return true;
  }

  function hideEmptyContainers(hasConstraint) {
    if (!scope) return;
    var containers = scope.querySelectorAll(
      '.panel, .admin-facility-list, .table-responsive, .col-lg-7, .col-lg-5, .facility-grid, .facility-tile, .membership-tier-card, .staff-ops-panel'
    );
    containers.forEach(function (container) {
      var contained = container.querySelectorAll('[data-page-search-item], [data-admin-search-item]');
      if (!contained.length) return;
      var anyVisible = Array.prototype.some.call(contained, function (el) { return !el.hidden; });
      container.classList.toggle('admin-search-hidden-block', !!hasConstraint && !anyVisible);
    });
  }

  function applyLocal(validation) {
    var items = getItems();
    var filters = readFilters();
    var filterCount = activeFilterCount(filters);
    var query = validation.query.toLowerCase();
    var rawQuery = validation.query;
    var total = items.length;
    var visible = 0;
    var hasConstraint = !!query || filterCount > 0;

    items.forEach(function (item) {
      var searchOk = !query || itemText(item).indexOf(query) !== -1;
      var filterOk = matchesFilters(item, filters);
      var match = searchOk && filterOk;
      item.hidden = !match;
      if (match) visible += 1;
    });

    hideEmptyContainers(hasConstraint);
    writeFilterCount(filterCount);
    syncClearFilters(filterCount);
    syncSearchClear(rawQuery);

    if (!validation.ok) {
      if (emptyEl) emptyEl.hidden = false;
      if (emptyTextEl) emptyTextEl.textContent = validation.error;
      setStatus(validation.error, true);
      hideResults();
      return { visible: 0, total: total, local: true };
    }

    if (!hasConstraint) {
      if (emptyEl) emptyEl.hidden = true;
      setStatus(total ? total + ' items on this page' : '', false);
      hideResults();
      return { visible: total, total: total, local: true };
    }

    if (visible === 0) {
      if (emptyEl) emptyEl.hidden = false;
      var parts = [];
      if (rawQuery) parts.push('\u201c' + rawQuery + '\u201d');
      if (filterCount) parts.push(filterCount === 1 ? '1 filter' : filterCount + ' filters');
      var msg = 'No results found for ' + (parts.join(' and ') || 'your search') + '.';
      if (emptyTextEl) emptyTextEl.textContent = msg;
      setStatus(msg, true);
      return { visible: 0, total: total, local: true };
    }

    if (emptyEl) emptyEl.hidden = true;
    setStatus(visible + ' of ' + total + ' match', false);
    hideResults();
    return { visible: visible, total: total, local: true };
  }

  function fetchGlobal(validation) {
    if (!validation.ok) {
      setStatus(validation.error, true);
      hideResults();
      return;
    }
    if (!validation.query) {
      setStatus('', false);
      hideResults();
      return;
    }

    if (abortController) abortController.abort();
    abortController = new AbortController();
    setStatus('Searching\u2026', false);

    fetch('/Search/Query?q=' + encodeURIComponent(validation.query), {
      headers: { Accept: 'application/json' },
      credentials: 'same-origin',
      signal: abortController.signal
    })
      .then(function (res) {
        if (!res.ok) throw new Error('bad status');
        return res.json();
      })
      .then(function (data) {
        var ok = data.ok === true || data.Ok === true;
        var error = data.error || data.Error || null;
        var list = data.results || data.Results || [];
        if (!ok || !list.length) {
          var msg = error || ("No results found for '" + validation.query + "'.");
          setStatus(msg, true);
          hideResults();
          return;
        }
        setStatus(list.length + ' result' + (list.length === 1 ? '' : 's'), false);
        renderResults(list);
      })
      .catch(function (err) {
        if (err && err.name === 'AbortError') return;
        setStatus('Search is temporarily unavailable. Try again.', true);
        hideResults();
      });
  }

  function run() {
    if (!input) return;
    var validation = validateQuery(input.value || '');
    syncSearchClear((input.value || '').trim());

    try {
      if (validation.query) sessionStorage.setItem(SEARCH_KEY, input.value || '');
      else sessionStorage.removeItem(SEARCH_KEY);
    } catch (e) { /* ignore */ }

    var items = getItems();
    var useLocal = mode === 'local' || (mode === 'auto' && items.length > 0);

    if (!validation.ok) {
      if (useLocal) applyLocal(validation);
      else {
        setStatus(validation.error, true);
        hideResults();
      }
      return;
    }

    if (useLocal) {
      var local = applyLocal(validation);
      // If local page filter found nothing, also offer global navigation hits.
      if (validation.query && local.visible === 0) {
        fetchGlobal(validation);
      }
      return;
    }

    fetchGlobal(validation);
  }

  function scheduleRun() {
    window.clearTimeout(debounceTimer);
    debounceTimer = window.setTimeout(run, DEBOUNCE_MS);
  }

  function clearSearch() {
    if (!input) return;
    input.value = '';
    try { sessionStorage.removeItem(SEARCH_KEY); } catch (e) { /* ignore */ }
    hideResults();
    run();
    input.focus();
  }

  function clearFilters() {
    filterControls.forEach(function (control) {
      control.value = '';
    });
    run();
  }

  if (input) {
    input.addEventListener('input', scheduleRun);
    input.addEventListener('search', run);
    input.addEventListener('keydown', function (event) {
      if (event.key === 'Escape') {
        event.preventDefault();
        clearSearch();
        return;
      }
      if (event.key === 'Enter') {
        event.preventDefault();
        run();
        var first = resultsEl && resultsEl.querySelector('[data-page-search-hit]');
        if (first) {
          window.location.href = first.getAttribute('href');
        }
      }
    });
  }

  if (clearBtn) clearBtn.addEventListener('click', clearSearch);

  filterControls.forEach(function (control) {
    control.addEventListener('change', run);
    if (control.type === 'date') control.addEventListener('input', scheduleRun);
  });
  if (clearFiltersBtn) clearFiltersBtn.addEventListener('click', clearFilters);

  document.addEventListener('click', function (event) {
    if (!resultsEl || resultsEl.hidden) return;
    if (root.contains(event.target)) return;
    hideResults();
  });

  var restored = '';
  try { restored = sessionStorage.getItem(SEARCH_KEY) || ''; } catch (e) { /* ignore */ }
  if (input && restored) input.value = restored;

  run();
})();
