// Visibility- & Minimize-Aware background polling helper.
// Drops background HTTP polling to 0 req/sec while the window is hidden or minimized to tray/taskbar,
// and optionally fires an immediate catch-up tick when restored.

export function isUiHiddenOrMinimized() {
  if (typeof document !== 'undefined' && document.hidden === true) return true;
  if (typeof window !== 'undefined' && window.__uccWindowMinimized === true) return true;
  return false;
}

export function startVisibilityAwarePoll(callback, intervalMs, { immediate = false, runOnResume = true } = {}) {
  if (typeof callback !== 'function') {
    const noop = () => {};
    noop.stop = noop;
    return noop;
  }

  const safeInterval = Math.max(250, Number(intervalMs) || 2500);
  let stopped = false;
  let inFlight = false;
  let wasHidden = isUiHiddenOrMinimized();
  let timerId = null;

  const invokeTick = () => {
    if (stopped) return;
    if (isUiHiddenOrMinimized()) {
      wasHidden = true;
      return;
    }
    wasHidden = false;
    if (inFlight) return;
    inFlight = true;
    try {
      const res = callback();
      if (res && typeof res.then === 'function') {
        res.catch(() => {}).finally(() => {
          inFlight = false;
        });
      } else {
        inFlight = false;
      }
    } catch {
      inFlight = false;
    }
  };

  const onVisibilityChange = () => {
    if (stopped) return;
    if (isUiHiddenOrMinimized()) {
      wasHidden = true;
      return;
    }
    if (wasHidden) {
      wasHidden = false;
      if (runOnResume) {
        invokeTick();
      }
    }
  };

  if (typeof document !== 'undefined' && typeof document.addEventListener === 'function') {
    document.addEventListener('visibilitychange', onVisibilityChange);
  }
  if (typeof window !== 'undefined' && typeof window.addEventListener === 'function') {
    window.addEventListener('ucc-window-visibility', onVisibilityChange);
  }

  timerId = setInterval(invokeTick, safeInterval);

  if (immediate) {
    invokeTick();
  }

  const stop = () => {
    if (stopped) return;
    stopped = true;
    if (timerId !== null) {
      clearInterval(timerId);
      timerId = null;
    }
    if (typeof document !== 'undefined' && typeof document.removeEventListener === 'function') {
      document.removeEventListener('visibilitychange', onVisibilityChange);
    }
    if (typeof window !== 'undefined' && typeof window.removeEventListener === 'function') {
      window.removeEventListener('ucc-window-visibility', onVisibilityChange);
    }
  };

  stop.stop = stop;
  Object.defineProperty(stop, 'active', {
    get: () => !stopped
  });
  return stop;
}
