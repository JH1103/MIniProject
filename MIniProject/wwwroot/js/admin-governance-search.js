(function () {
  'use strict';

  var root = document.querySelector('[data-admin-search]');
  var filterRoot = document.querySelector('[data-admin-filters]');
  var scope = document.querySelector('[data-admin-search-scope]');
  if (!scope) return;

  var input = root ? root.querySelector('#admin-governance-search') : null;
  var clearBtn = root ? root.querySelector('[data-admin-search-clear]') : null;
  var statusEl = root ? root.querySelector('[data-admin-search-status]') : null;
  var emptyEl = document.querySelector('[data-admin-search-empty]');
  var emptyTextEl = emptyEl ? emptyEl.querySelector('[data-admin-search-empty-text]') : null;

  var tab = (filterRoot && filterRoot.getAttribute('data-admin-filters-tab'))
    || (root && root.getAttribute('data-admin-search-tab'))
    || 'facilities';

  var SEARCH_KEY = 'kp-admin-governance-search';
  var FILTER_KEY = 'kp-admin-governance-filters-' + tab;
  var DEBOUNCE_MS = 180;
  var debounceTimer = null;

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
    return Array.prototype.slice.call(scope.querySelectorAll('[data-admin-search-item]'));
  }

  function itemText(el) {
    return (el.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
  }

  function setStatus(message) {
    if (statusEl) statusEl.textContent = message || '';
  }

  function syncSearchClear(query) {
    if (!clearBtn) return;
    clearBtn.hidden = !query;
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

  function persistSearch(query) {
    try {
      if (query) sessionStorage.setItem(SEARCH_KEY, query);
      else sessionStorage.removeItem(SEARCH_KEY);
    } catch (e) { /* ignore */ }
  }

  function persistFilters(state) {
    try {
      if (activeFilterCount(state) > 0) {
        sessionStorage.setItem(FILTER_KEY, JSON.stringify(state));
      } else {
        sessionStorage.removeItem(FILTER_KEY);
      }
    } catch (e) { /* ignore */ }
  }

  function restoreFilters() {
    var saved = null;
    try {
      saved = sessionStorage.getItem(FILTER_KEY);
    } catch (e) { /* ignore */ }
    if (!saved) return;
    var state;
    try {
      state = JSON.parse(saved);
    } catch (e) {
      return;
    }
    if (!state || typeof state !== 'object') return;
    filterControls.forEach(function (control) {
      var key = control.getAttribute('data-admin-filter');
      if (!key || state[key] == null) return;
      var wanted = String(state[key]);
      if (control.tagName === 'SELECT') {
        var options = Array.prototype.slice.call(control.options);
        if (!options.some(function (opt) { return opt.value === wanted; })) return;
      }
      control.value = wanted;
    });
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
    var containers = scope.querySelectorAll('.panel, .admin-facility-list, .table-responsive, .col-lg-7, .col-lg-5');
    containers.forEach(function (container) {
      var contained = container.querySelectorAll('[data-admin-search-item]');
      if (!contained.length) return;
      var anyVisible = Array.prototype.some.call(contained, function (el) { return !el.hidden; });
      container.classList.toggle('admin-search-hidden-block', !!hasConstraint && !anyVisible);
    });
  }

  var MAX_LEN = 80;

  function validateQuery(raw) {
    var trimmed = (raw || '').trim();
    if (!trimmed) return { ok: true, query: '', error: null };
    if (trimmed.length > MAX_LEN) {
      return {
        ok: false,
        query: trimmed,
        error: 'Invalid search: query is too long (max ' + MAX_LEN + ' characters).'
      };
    }
    if (!/[A-Za-z0-9]/.test(trimmed)) {
      return {
        ok: false,
        query: trimmed,
        error: 'Invalid search: enter letters, numbers, or an ID like B0001.'
      };
    }
    return { ok: true, query: trimmed, error: null };
  }

  function applyAll() {
    var rawValue = (input && input.value) || '';
    var validation = validateQuery(rawValue);
    var query = validation.ok ? validation.query.toLowerCase() : validation.query.toLowerCase();
    var rawQuery = validation.query;
    var filters = readFilters();
    var filterCount = activeFilterCount(filters);
    var items = getItems();
    var total = items.length;
    var visible = 0;
    var hasConstraint = !!rawQuery || filterCount > 0;

    if (!validation.ok) {
      items.forEach(function (item) { item.hidden = true; });
      hideEmptyContainers(true);
      syncSearchClear(rawQuery);
      writeFilterCount(filterCount);
      syncClearFilters(filterCount);
      if (emptyEl) emptyEl.hidden = false;
      if (emptyTextEl) emptyTextEl.textContent = validation.error;
      setStatus(validation.error);
      if (statusEl) {
        statusEl.classList.add('page-search__status--error');
        statusEl.setAttribute('role', 'alert');
      }
      return;
    }

    if (statusEl) {
      statusEl.classList.remove('page-search__status--error');
      statusEl.setAttribute('role', 'status');
    }

    items.forEach(function (item) {
      var searchOk = !query || itemText(item).indexOf(query) !== -1;
      var filterOk = matchesFilters(item, filters);
      var match = searchOk && filterOk;
      item.hidden = !match;
      if (match) visible += 1;
    });

    hideEmptyContainers(hasConstraint);
    syncSearchClear(rawQuery);
    writeFilterCount(filterCount);
    syncClearFilters(filterCount);

    if (!hasConstraint) {
      if (emptyEl) emptyEl.hidden = true;
      setStatus(total ? total + ' items in this tab' : '');
      return;
    }

    if (visible === 0) {
      if (emptyEl) emptyEl.hidden = false;
      var parts = [];
      if (rawQuery) parts.push('\u201c' + rawQuery + '\u201d');
      if (filterCount) parts.push(filterCount === 1 ? '1 filter' : filterCount + ' filters');
      var msg = 'No results found for ' + parts.join(' and ') + '.';
      if (emptyTextEl) emptyTextEl.textContent = msg;
      setStatus(msg);
      if (statusEl) {
        statusEl.classList.add('page-search__status--error');
        statusEl.setAttribute('role', 'alert');
      }
      return;
    }

    if (emptyEl) emptyEl.hidden = true;
    setStatus(visible + ' of ' + total + ' match');
  }

  function scheduleApply() {
    window.clearTimeout(debounceTimer);
    debounceTimer = window.setTimeout(function () {
      var value = (input && input.value) || '';
      persistSearch(value);
      persistFilters(readFilters());
      applyAll();
    }, DEBOUNCE_MS);
  }

  function clearSearch() {
    if (!input) return;
    input.value = '';
    persistSearch('');
    applyAll();
    input.focus();
  }

  function clearFilters() {
    filterControls.forEach(function (control) {
      control.value = '';
    });
    persistFilters({});
    applyAll();
  }

  if (input) {
    input.addEventListener('input', scheduleApply);
    input.addEventListener('search', function () {
      persistSearch(input.value || '');
      persistFilters(readFilters());
      applyAll();
    });
    input.addEventListener('keydown', function (event) {
      if (event.key === 'Escape') {
        event.preventDefault();
        clearSearch();
      }
    });
  }

  if (clearBtn) {
    clearBtn.addEventListener('click', clearSearch);
  }

  filterControls.forEach(function (control) {
    control.addEventListener('change', function () {
      persistFilters(readFilters());
      applyAll();
    });
    if (control.type === 'date') {
      control.addEventListener('input', scheduleApply);
    }
  });

  if (clearFiltersBtn) {
    clearFiltersBtn.addEventListener('click', clearFilters);
  }

  var restoredSearch = '';
  try {
    restoredSearch = sessionStorage.getItem(SEARCH_KEY) || '';
  } catch (e) { /* ignore */ }
  if (input && restoredSearch) {
    input.value = restoredSearch;
  }

  restoreFilters();
  applyAll();
})();
