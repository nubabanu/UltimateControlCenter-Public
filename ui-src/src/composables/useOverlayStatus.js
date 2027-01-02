import { computed, ref } from 'vue';

export function useOverlayStatus(readStatus) {
  const ovStatus = ref(null);
  const pending = ref(0);
  const ovBusy = computed(() => pending.value > 0);
  let generation = 0;
  let tail = Promise.resolve();

  async function loadOverlayStatus() {
    if (ovBusy.value) return;
    const request = ++generation;
    try {
      const result = await readStatus();
      if (result?.ok && request === generation) ovStatus.value = result;
    } catch { /* Keep the last reading until the next poll. */ }
  }

  function syncOverlayStatus(result) {
    if (!result?.ok) return;
    ++generation;
    ovStatus.value = result;
  }

  function queueOverlayWrite(write) {
    // Invalidate reads now. A resolved poll can run before the first queued callback.
    ++generation;
    ++pending.value;
    const job = tail.then(write);
    // Report failure to this caller while allowing later edits to proceed.
    tail = job.catch(() => {});
    return job.finally(() => { --pending.value; });
  }

  return { ovStatus, ovBusy, loadOverlayStatus, syncOverlayStatus, queueOverlayWrite };
}
