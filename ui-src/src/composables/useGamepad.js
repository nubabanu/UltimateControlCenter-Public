import { store, api, switchTab } from '../stores/appStore';
import { jukebox, jukeboxTogglePlay, playRandomOstTrack } from './useJukebox';
import { confirmState, resolveConfirmModal } from './useConfirm';
import { sharedCardMenu, hidePosterQuickMenu } from '../components/CardContextMenu.vue';
import { useViewPref } from '../utils/viewPrefs';

const gamepadTabMode = useViewPref('shortcuts', 'gamepadTabMode', 'LB/RB');

const TAB_ORDER = [
  'tab-overview', 'tab-quick', 'tab-assistant', 'tab-friends', 'tab-brain',
  'tab-games', 'tab-cinema', 'tab-tvseries', 'tab-music', 'tab-collections',
  'tab-downloads', 'tab-perf', 'tab-drivers', 'tab-displays', 'tab-audio', 'tab-devices',
  'tab-cleanup', 'tab-setup', 'tab-customize', 'tab-doctor', 'tab-manual'
];

let gpFocusedEl = null;
let gpLastNavMs = 0;
let gpPrevButtons = {};
let started = false;
let rafId = 0;

function getNavigableElements() {
  const tv = document.querySelector('.tv-overlay');
  const modal = document.querySelector('.modal-backdrop .modal-box, .drawer-panel');
  const root = modal || tv || document.querySelector('.view-pane');
  if (!root) return [];
  return Array.from(root.querySelectorAll(
    "button:not(:disabled), .hero-btn-card, .poster-card, .nav-btn, .chip, [role='button'], select, input[type='checkbox']"
  )).filter(el => {
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0;
  });
}

function setFocus(el) {
  if (gpFocusedEl && gpFocusedEl !== el) gpFocusedEl.classList.remove('gp-focus');
  gpFocusedEl = el;
  if (gpFocusedEl) {
    gpFocusedEl.classList.add('gp-focus');
    gpFocusedEl.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'smooth' });
  }
}

function moveSpatial(dx, dy) {
  const list = getNavigableElements();
  if (!list.length) return;
  if (!gpFocusedEl || !document.body.contains(gpFocusedEl) || !list.includes(gpFocusedEl)) {
    setFocus(list[0]);
    return;
  }
  const cur = gpFocusedEl.getBoundingClientRect();
  const cx = cur.left + cur.width / 2;
  const cy = cur.top + cur.height / 2;
  let best = null;
  let bestScore = Infinity;
  for (const el of list) {
    if (el === gpFocusedEl) continue;
    const r = el.getBoundingClientRect();
    const vx = (r.left + r.width / 2) - cx;
    const vy = (r.top + r.height / 2) - cy;
    if (dx !== 0 && (Math.sign(vx) !== dx || Math.abs(vx) < 8)) continue;
    if (dy !== 0 && (Math.sign(vy) !== dy || Math.abs(vy) < 8)) continue;
    const score = (dx !== 0 ? Math.abs(vx) : Math.abs(vy)) + (dx !== 0 ? Math.abs(vy) : Math.abs(vx)) * 2.5;
    if (score < bestScore) { bestScore = score; best = el; }
  }
  if (best) setFocus(best);
}

export function closeTopModal() {
  if (confirmState.open) { resolveConfirmModal(false); return true; }
  if (sharedCardMenu.open) { hidePosterQuickMenu(); return true; }
  if (store.infoModal?.open) { store.infoModal.open = false; return true; }
  if (store.omniboxOpen) { store.omniboxOpen = false; return true; }
  if (store.layoutPopoverOpen) { store.layoutPopoverOpen = false; return true; }
  if (store.eventDrawerOpen) { store.eventDrawerOpen = false; return true; }
  if (store.downloadsDrawerOpen) { store.downloadsDrawerOpen = false; return true; }
  if (store.consoleOpen) { store.consoleOpen = false; return true; }
  if (store.firstRunWizardOpen) { store.firstRunWizardOpen = false; return true; }
  if (store.autoTuneModal?.open) { store.autoTuneModal.open = false; return true; }
  if (store.askGameModal?.open) { store.askGameModal.open = false; return true; }
  if (store.collectionModal?.open) { store.collectionModal.open = false; return true; }
  if (store.playniteModal?.open) { store.playniteModal.open = false; return true; }
  if (store.hydraModal?.open) { store.hydraModal.open = false; return true; }
  if (store.dlcModal?.open) { store.dlcModal.open = false; return true; }
  if (store.updatesModal?.open) { store.updatesModal.open = false; return true; }
  if (store.steamParityModal?.open) { store.steamParityModal.open = false; return true; }
  if (store.gameStudioId) { store.gameStudioId = null; return true; }
  if (store.filmDossierId) { document.querySelector('[data-film-close]')?.click(); return true; }
  if (store.openTvSeriesId) { store.openTvSeriesId = null; return true; }
  if (jukebox.queueModalOpen) { jukebox.queueModalOpen = false; return true; }
  if (store.tvMode) { store.tvMode = false; return true; }
  return false;
}

export function startGamepadEngine() {
  if (started) return;
  started = true;

  function ensureLoopRunning() {
    if (rafId || document.hidden) return;
    rafId = requestAnimationFrame(loop);
  }

  function loop() {
    rafId = 0;
    if (document.hidden) return;

    const pads = navigator.getGamepads ? Array.from(navigator.getGamepads()).filter(Boolean) : [];
    if (store.padCount !== pads.length) store.padCount = pads.length;

    // Sleep at 0% CPU when no gamepads are connected; wake automatically on 'gamepadconnected' / focus!
    if (pads.length === 0) {
      gpPrevButtons = {};
      return;
    }

    const gp = pads[0];
    const now = performance.now();
    const pressed = i => !!(gp.buttons[i] && gp.buttons[i].pressed);
    const justPressed = i => pressed(i) && !gpPrevButtons[i];

    const axX = gp.axes[0] || 0;
    const axY = gp.axes[1] || 0;
    let dx = pressed(15) || axX > 0.58 ? 1 : (pressed(14) || axX < -0.58 ? -1 : 0);
    let dy = pressed(13) || axY > 0.58 ? 1 : (pressed(12) || axY < -0.58 ? -1 : 0);
    if (dx !== 0 && dy !== 0) {
      if (Math.abs(axX) > Math.abs(axY)) dy = 0; else dx = 0;
    }
    if ((dx !== 0 || dy !== 0) && now - gpLastNavMs > 175) {
      moveSpatial(dx, dy);
      gpLastNavMs = now;
    }

    if (justPressed(0) && gpFocusedEl) gpFocusedEl.click();
    if (justPressed(1)) closeTopModal();
    if (justPressed(3) && store.activeTab === 'tab-music') playRandomOstTrack();
    if (justPressed(8)) store.omniboxOpen = !store.omniboxOpen;
    const tabMode = gamepadTabMode.value || 'LB/RB';
    const tabPrevBtn = tabMode === 'LT/RT' ? 6 : 4;
    const tabNextBtn = tabMode === 'LT/RT' ? 7 : 5;
    if (tabMode !== 'Off' && (justPressed(tabPrevBtn) || justPressed(tabNextBtn))) {
      const delta = justPressed(tabNextBtn) ? 1 : -1;
      if (store.tvMode) {
        window.dispatchEvent(new CustomEvent('ucc-tv-shelf-step', { detail: delta }));
      } else {
        closeTopModal();
        const idx = Math.max(0, TAB_ORDER.indexOf(store.activeTab));
        switchTab(TAB_ORDER[(idx + delta + TAB_ORDER.length) % TAB_ORDER.length]);
      }
    }
    if (justPressed(9)) {
      if (jukebox.album) jukeboxTogglePlay();
      else api('/api/music/action', { action: 'mediaKey', key: 'playPause' });
    }

    const nextPrev = {};
    gp.buttons.forEach((b, i) => { nextPrev[i] = !!b.pressed; });
    gpPrevButtons = nextPrev;

    rafId = requestAnimationFrame(loop);
  }

  window.addEventListener('gamepadconnected', () => ensureLoopRunning());
  window.addEventListener('gamepaddisconnected', () => {
    const pads = navigator.getGamepads ? Array.from(navigator.getGamepads()).filter(Boolean) : [];
    store.padCount = pads.length;
  });
  window.addEventListener('focus', () => ensureLoopRunning());
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden) ensureLoopRunning();
  });

  ensureLoopRunning();
}
