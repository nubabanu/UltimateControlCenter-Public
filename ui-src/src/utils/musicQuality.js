export const QUALITY_TIERS = [
  { id: 'wav',      short: 'WAV',      label: 'WAV Uncompressed',    kbps: 1411, mbPerMin: 10.58, avgSongMb: 39.7, losslessContainer: true,  note: 'Largest size, uncompressed PCM' },
  { id: 'flac',     short: 'FLAC',     label: 'FLAC Lossless',       kbps: 900,  mbPerMin: 6.75,  avgSongMb: 25.3, losslessContainer: true,  note: 'Lossless container (no extra detail from lossy web streams)' },
  { id: 'mp3_320',  short: 'MP3 320k', label: 'MP3 320 kbps',        kbps: 320,  mbPerMin: 2.40,  avgSongMb: 9.0,  losslessContainer: false, note: 'Universal max compatibility, crisp audio' },
  { id: 'm4a_256',  short: 'M4A 256k', label: 'M4A / AAC 256 kbps',  kbps: 256,  mbPerMin: 1.92,  avgSongMb: 7.2,  losslessContainer: false, note: 'Modern AAC, ~20% smaller than MP3 320' },
  { id: 'mp3_192',  short: 'MP3 192k', label: 'MP3 192 kbps',        kbps: 192,  mbPerMin: 1.44,  avgSongMb: 5.4,  losslessContainer: false, note: 'Balanced quality vs size' },
  { id: 'opus_160', short: 'Opus 160', label: 'Opus 160 kbps',       kbps: 160,  mbPerMin: 1.20,  avgSongMb: 4.5,  losslessContainer: false, note: 'Best quality per MB (rivals MP3 256)' },
  { id: 'mp3_128',  short: 'MP3 128k', label: 'MP3 128 kbps',        kbps: 128,  mbPerMin: 0.96,  avgSongMb: 3.6,  losslessContainer: false, note: 'Compact files for big playlists' },
  { id: 'opus_96',  short: 'Opus 96',  label: 'Opus 96 kbps',        kbps: 96,   mbPerMin: 0.72,  avgSongMb: 2.7,  losslessContainer: false, note: 'Smallest archive (~380 songs / GB)' }
];

export const AVG_SONG_SEC = 225; // 3:45 fallback when source omits duration

export function getTier(id) {
  return QUALITY_TIERS.find(t => t.id === id) || QUALITY_TIERS[2];
}

export function totalDurationSec(tracks) {
  if (!Array.isArray(tracks)) return 0;
  return tracks.reduce((sum, t) => sum + ((t?.durationSec || 0) > 0 ? t.durationSec : AVG_SONG_SEC), 0);
}

export function hasEstimatedDurations(tracks) {
  if (!Array.isArray(tracks) || !tracks.length) return false;
  return tracks.some(t => !((t?.durationSec || 0) > 0));
}

export function estimateMbForSeconds(sec, qualityId) {
  const tier = getTier(qualityId);
  return ((sec || 0) * tier.kbps / 8) / 1024;
}

export function estimateMbForCount(count, qualityId) {
  return estimateMbForSeconds((count || 0) * AVG_SONG_SEC, qualityId);
}

export function estimateMbForTracks(tracks, qualityId) {
  return estimateMbForSeconds(totalDurationSec(tracks), qualityId);
}

export function formatSize(mb) {
  const n = Number(mb) || 0;
  if (n >= 1024) return `${(n / 1024).toFixed(2)} GB`;
  if (n >= 100) return `${Math.round(n)} MB`;
  if (n >= 1) return `${n.toFixed(1)} MB`;
  return `${n.toFixed(2)} MB`;
}

export function bestQualityForBudgetMb(sec, budgetMb) {
  if (!budgetMb || budgetMb <= 0) return null;
  for (const tier of QUALITY_TIERS) {
    if (estimateMbForSeconds(sec, tier.id) <= budgetMb) return tier;
  }
  return null;
}

export function formatTotalTime(sec) {
  const s = Math.max(0, Math.round(sec || 0));
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  if (h > 0) return `${h}h ${m}m`;
  const r = s % 60;
  return `${m}m ${r}s`;
}
