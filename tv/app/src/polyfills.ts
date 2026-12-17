// Runtime APIs that build.target can't lower, for Tizen 5.5 (Chromium 69). Imported first.
// Preact schedules every re-render with queueMicrotask (Chromium 71+): without it only the
// first render works and the remote does nothing (#37).

if (typeof queueMicrotask !== 'function') {
  const resolved = Promise.resolve();
  window.queueMicrotask = (cb: VoidFunction) => {
    resolved.then(cb).catch((e) => setTimeout(() => { throw e; }));
  };
}
