(() => {
  const THEME_KEY = 'kp-theme';

  const readStoredTheme = () => {
    try {
      const fromStorage = localStorage.getItem(THEME_KEY);
      if (fromStorage === 'light' || fromStorage === 'dark') return fromStorage;
    } catch (_) { /* private mode */ }
    const match = document.cookie.match(/(?:^|;\s*)kp-theme=([^;]+)/);
    if (match) {
      const fromCookie = decodeURIComponent(match[1]);
      if (fromCookie === 'light' || fromCookie === 'dark') return fromCookie;
    }
    return null;
  };

  const persistTheme = (theme) => {
    try { localStorage.setItem(THEME_KEY, theme); } catch (_) { /* private mode */ }
    const maxAge = 60 * 60 * 24 * 365;
    document.cookie = `${THEME_KEY}=${encodeURIComponent(theme)}; path=/; max-age=${maxAge}; SameSite=Lax`;
  };

  const syncToggleUi = (theme) => {
    const nextLabel = theme === 'dark' ? 'Light' : 'Dark';
    const nextAria = theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme';
    document.querySelectorAll('[data-theme-toggle]').forEach((btn) => {
      const label = btn.querySelector('.theme-toggle__label');
      const moon = btn.querySelector('.theme-toggle__icon--moon');
      const sun = btn.querySelector('.theme-toggle__icon--sun');
      if (label) {
        label.textContent = btn.classList.contains('theme-toggle--drawer')
          ? `${nextLabel} theme`
          : nextLabel;
      }
      if (moon) moon.hidden = theme === 'dark';
      if (sun) sun.hidden = theme !== 'dark';
      btn.setAttribute('aria-label', nextAria);
      btn.setAttribute('title', `${nextLabel} theme`);
      btn.setAttribute('aria-pressed', theme === 'dark' ? 'true' : 'false');
    });
  };

  const applyTheme = (theme, { persist = true } = {}) => {
    const next = theme === 'dark' ? 'dark' : 'light';
    document.documentElement.setAttribute('data-theme', next);
    document.documentElement.setAttribute('data-bs-theme', next === 'dark' ? 'dark' : 'light');
    if (persist) persistTheme(next);
    syncToggleUi(next);
    window.dispatchEvent(new CustomEvent('kp-themechange', { detail: { theme: next } }));
  };

  const currentTheme = () =>
    document.documentElement.getAttribute('data-theme') === 'dark' ? 'dark' : 'light';

  applyTheme(readStoredTheme() || currentTheme(), { persist: false });

  document.querySelectorAll('[data-theme-toggle]').forEach((btn) => {
    btn.addEventListener('click', () => {
      applyTheme(currentTheme() === 'dark' ? 'light' : 'dark');
    });
  });

  const flashes = document.querySelectorAll('.flash');
  flashes.forEach((el) => {
    setTimeout(() => {
      el.style.transition = 'opacity .4s ease, transform .4s ease';
      el.style.opacity = '0';
      el.style.transform = 'translateY(-6px)';
    }, 4200);
  });

  const navToggle = document.getElementById('navToggle');
  const navClose = document.getElementById('navClose');
  const navBackdrop = document.getElementById('navBackdrop');
  const siteDrawer = document.getElementById('siteDrawer');

  const setNavOpen = (open) => {
    document.body.classList.toggle('nav-open', open);
    if (navToggle) {
      navToggle.setAttribute('aria-expanded', open ? 'true' : 'false');
      navToggle.setAttribute('aria-label', open ? 'Close navigation menu' : 'Open navigation menu');
    }
    if (siteDrawer) {
      siteDrawer.setAttribute('aria-hidden', open ? 'false' : 'true');
    }
    if (navBackdrop) {
      if (open) navBackdrop.removeAttribute('hidden');
      else navBackdrop.setAttribute('hidden', '');
    }
  };

  const closeNav = () => setNavOpen(false);
  const toggleNav = () => setNavOpen(!document.body.classList.contains('nav-open'));

  navToggle?.addEventListener('click', (event) => {
    event.stopPropagation();
    toggleNav();
  });
  navClose?.addEventListener('click', closeNav);
  navBackdrop?.addEventListener('click', closeNav);

  siteDrawer?.querySelectorAll('a.nav-link').forEach((link) => {
    link.addEventListener('click', () => {
      if (window.matchMedia('(max-width: 991.98px)').matches) {
        closeNav();
      }
    });
  });

  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape') closeNav();
  });

  window.addEventListener('resize', () => {
    if (window.matchMedia('(min-width: 992px)').matches) {
      closeNav();
    }
  });

  const backToTop = document.getElementById('backToTop');
  if (backToTop) {
    const toggleBackToTop = () => {
      const show = window.scrollY > 320;
      backToTop.hidden = !show;
      backToTop.classList.toggle('is-visible', show);
    };
    window.addEventListener('scroll', toggleBackToTop, { passive: true });
    toggleBackToTop();
    backToTop.addEventListener('click', () => {
      window.scrollTo({ top: 0, behavior: 'smooth' });
    });
  }

  const tiles = document.querySelectorAll('.facility-tile');
  tiles.forEach((tile, index) => {
    tile.style.animationDelay = `${index * 70}ms`;
  });

  document.querySelectorAll('[data-flip-card]').forEach((card) => {
    const toggle = () => card.classList.toggle('is-flipped');
    card.addEventListener('click', toggle);
    card.addEventListener('keydown', (event) => {
      if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        toggle();
      }
    });
  });

  document.querySelectorAll('[data-password-toggle]').forEach((button) => {
    button.addEventListener('click', () => {
      const field = button.closest('.password-field');
      const input = field?.querySelector('input');
      if (!input) return;

      const showing = input.type === 'text';
      input.type = showing ? 'password' : 'text';
      button.setAttribute('aria-pressed', showing ? 'false' : 'true');
      button.setAttribute('aria-label', showing ? 'Show password' : 'Hide password');
      button.setAttribute('title', showing ? 'Show password' : 'Hide password');

      const eye = button.querySelector('.icon-eye');
      const eyeOff = button.querySelector('.icon-eye-off');
      if (eye && eyeOff) {
        eye.hidden = !showing;
        eyeOff.hidden = showing;
      }
    });
  });

  const cardInput = document.querySelector('[data-card-number="true"]');
  if (cardInput) {
    const status = document.getElementById('cardNumberStatus');

    const formatCardNumber = (value) => {
      const digits = value.replace(/\D/g, '').slice(0, 16);
      return digits.replace(/(\d{4})(?=\d)/g, '$1 ').trim();
    };

    const updateStatus = () => {
      if (!status) return;
      const digits = cardInput.value.replace(/\D/g, '');
      if (digits.length === 0) {
        status.textContent = '';
        status.className = 'small mt-1 muted';
        return;
      }
      if (digits.length < 16) {
        status.textContent = `${digits.length} / 16 digits`;
        status.className = 'small mt-1 muted';
        return;
      }
      status.textContent = '16-digit card number ready.';
      status.className = 'small mt-1 text-success';
    };

    cardInput.addEventListener('input', () => {
      const start = cardInput.selectionStart || 0;
      const before = cardInput.value.length;
      cardInput.value = formatCardNumber(cardInput.value);
      const after = cardInput.value.length;
      const next = Math.max(0, start + (after - before));
      cardInput.setSelectionRange(next, next);
      updateStatus();
    });

    cardInput.addEventListener('blur', updateStatus);
    cardInput.value = formatCardNumber(cardInput.value);
    updateStatus();
  }
})();
