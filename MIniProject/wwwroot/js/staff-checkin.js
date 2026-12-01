(() => {
  const statusEl = document.getElementById('qrScannerStatus');
  const startBtn = document.getElementById('qrStartBtn');
  const stopBtn = document.getElementById('qrStopBtn');
  const passInput = document.getElementById('passCodeInput');
  const form = document.getElementById('checkInForm');
  if (!statusEl || !startBtn || !passInput || !form || typeof Html5Qrcode === 'undefined') {
    if (statusEl) statusEl.textContent = 'Camera scanner unavailable. Use manual pass code entry below.';
    return;
  }

  const reader = new Html5Qrcode('qrReader');
  let running = false;
  let submitting = false;

  const setStatus = (text) => { statusEl.textContent = text; };

  const onScanSuccess = async (decodedText) => {
    const code = (decodedText || '').trim();
    if (!code || submitting) return;
    submitting = true;
    passInput.value = code;
    setStatus(`Scanned ${code}. Looking up booking details…`);
    try { await stopCamera(); } catch { /* ignore */ }
    form.requestSubmit(document.getElementById('lookupSubmit'));
  };

  const startCamera = async () => {
    if (running) return;
    setStatus('Requesting camera permission…');
    try {
      await reader.start(
        { facingMode: 'environment' },
        { fps: 10, qrbox: { width: 220, height: 220 } },
        onScanSuccess,
        () => {}
      );
      running = true;
      startBtn.hidden = true;
      stopBtn.hidden = false;
      setStatus('Camera ready. Align the member digital card within the frame.');
    } catch (err) {
      console.error(err);
      try {
        await reader.start(
          { facingMode: 'user' },
          { fps: 10, qrbox: { width: 220, height: 220 } },
          onScanSuccess,
          () => {}
        );
        running = true;
        startBtn.hidden = true;
        stopBtn.hidden = false;
        setStatus('Camera ready. Align the member digital card within the frame.');
      } catch (fallbackErr) {
        console.error(fallbackErr);
        setStatus('Camera access denied or unavailable. Allow camera permission, or enter the pass code manually.');
        startBtn.hidden = false;
        stopBtn.hidden = true;
      }
    }
  };

  const stopCamera = async () => {
    if (!running) return;
    await reader.stop();
    running = false;
    startBtn.hidden = false;
    stopBtn.hidden = true;
    setStatus('Camera stopped. Press Start camera to scan again, or enter a pass code manually.');
  };

  startBtn.addEventListener('click', startCamera);
  stopBtn.addEventListener('click', () => stopCamera().catch(() => {}));

  const clearancePanel = document.querySelector('[data-staff-op="clearance"]');
  const isClearanceVisible = () => !clearancePanel || !clearancePanel.hidden;

  document.addEventListener('staff-ops:change', (event) => {
    const op = event?.detail?.op;
    if (op === 'clearance') {
      if (isClearanceVisible() && !running) startCamera();
      return;
    }
    stopCamera().catch(() => {});
  });

  if (isClearanceVisible()) {
    startCamera();
  }
})();
