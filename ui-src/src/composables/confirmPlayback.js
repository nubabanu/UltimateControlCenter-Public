import { askConfirm } from './useConfirm';

export function needsWindowsMix(player) {
  return ['CoupleCouchTv', 'TvPlusSpeakersCinema'].includes(player);
}

export async function confirmPlayback(player) {
  if (!needsWindowsMix(player)) return true;
  const target = player === 'CoupleCouchTv' ? 'Headphones 1 → Headphones 2' : 'TV speakers → Room speakers';
  return askConfirm({
    title: 'Mirror the full Windows audio output?',
    message: target + '. This includes calls and notifications on the first device. The mirror stops when this film closes. The two devices may have different delays. Change their assignments in Movies → Playback preferences.',
    confirmText: 'Mirror for this film',
    cancelText: 'Cancel',
    danger: false
  });
}
