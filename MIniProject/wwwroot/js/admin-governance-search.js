(function () {
  'use strict';

  var root = document.querySelector('[data-admin-search]');
  if (!root) return;

  var input = root.querySelector('#admin-governance-search');
  var clearBtn = root.querySelector('[data-admin-search-clear]');
  var statusEl = root.querySelector('[data-admin-search-status]');
  var emptyEl = document.querySelector('[data-admin-search-empty]');
  var emptyTextEl = emptyEl ? emptyEl.querySelector('[data-admin-search-empty-text]') : null;
  var scope = document.querySelector('[data-admin-search-scope]');
  if (!input || !scope) return;

  var STORAGE_KEY = 'kp-admin-governance-search';
  var DEBOUNCE_MS = 180;
  var debounceTimer = null;

  function getItems() {
    return Array.prototype.slice.call(scope.querySelectorAll('[data-admin-search-item]'));
  }

  function itemText(el) {
    return (el.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
  }

  function setStatus(message) {
    if (statusEl) statusEl.textContent = message || '';
  }

  function syncClearButton(query) {
    if (!clearBtn) return;
    clearBtn.hidden = !query;
  }

  function applyFilter(rawQuery) {
    var query = (rawQuery || '').trim().toLowerCase();
    var items = getItems();
    var total = items.length;
    var visible = 0;

    items.forEach(function (item) {
      var match = !query || itemText(item).indexOf(query) !== -1;
      item.hidden = !match;
      if (match) visible += 1;
    });

    // Hide table / panel containers that have searchable items but none visible.
    var containers = scope.querySelectorAll('.panel, .admin-facility-list, .table-responsive, .col-lg-7, .col-lg-5');
    containers.forEach(function (container) {
      var contained = container.querySelectorAll('[data-admin-search-item]');
      if (!contained.length) return;
      var anyVisible = Array.prototype.some.call(contained, function (el) { return !el.hidden; });
      container.classList.toggle('admin-search-hidden-block', !!query && !anyVisible);
    });

    syncClearButton(query);

    if (!query) {
      if (emptyEl) emptyEl.hidden = true;
      setStatus(total ? total + ' items in this tab' : '');
      return;
    }

    if (visible === 0) {
      if (emptyEl) emptyEl.hidden = false;
      if (emptyTextEl) emptyTextEl.textContent = 'No results for “' + rawQuery.trim() + '”.';
      setStatus('No results for “' + rawQuery.trim() + '”.');
      return;
    }

    if (emptyEl) emptyEl.hidden = true;
    setStatus(visible + ' of ' + total + ' match');
  }

  function persist(query) {
    try {
      if (query) sessionStorage.setItem(STORAGE_KEY, query);
      else sessionStorage.removeItem(STORAGE_KEY);
    } catch (e) { /* ignore */ }
  }

  function scheduleApply() {
    window.clearTimeout(debounceTimer);
    debounceTimer = window.setTimeout(function () {
      var value = input.value || '';
      persist(value);
      applyFilter(value);
    }, DEBOUNCE_MS);
  }

  function clearSearch() {
    input.value = '';
    persist('');
    applyFilter('');
    input.focus();
  }

  input.addEventListener('input', scheduleApply);
  input.addEventListener('search', function () {
    // Native clear (x) on type=search
    persist(input.value || '');
    applyFilter(input.value || '');
  });

  input.addEventListener('keydown', function (event) {
    if (event.key === 'Escape') {
      event.preventDefault();
      clearSearch();
    }
  });

  if (clearBtn) {
    clearBtn.addEventListener('click', function () {
      clearSearch();
    });
  }

  var restored = '';
  try {
    restored = sessionStorage.getItem(STORAGE_KEY) || '';
  } catch (e) { /* ignore */ }

  if (restored) {
    input.value = restored;
  }
  applyFilter(input.value || '');
})();
