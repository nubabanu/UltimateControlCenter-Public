import { askConfirm } from './useConfirm';
import { uiLang } from './useI18n';
import { api, loadFilms } from '../stores/appStore';

export function filmText(en, de, tr) {
  return uiLang.value === 'de' ? de : uiLang.value === 'tr' ? tr : en;
}

export async function reviewFilmRemoval(films, mode = 'fileOnly') {
  const plans = [];
  for (const film of films) {
    const input = { id: film.id, path: film.filePath, mode };
    const plan = await api('/api/cinema/delete', input);
    if (!plan?.ok || !plan.preview || !plan.files?.length || !plan.stamp) {
      return { ok: false, message: plan?.message || 'Cannot verify affected files.' };
    }
    plans.push({ input: { ...input, stamp: plan.stamp }, folders: plan.folders || [], files: plan.files });
  }
  const paths = plans.flatMap(plan => [...plan.folders.map(dir => dir + '/'), ...plan.files]);
  const title = filmText('Review files to recycle', 'Dateien zum Entfernen prüfen', 'Silinecek dosyaları kontrol et');
  const caution = filmText('This affects files on disk. Recovery is not guaranteed.',
    'Dies betrifft Dateien auf dem Datenträger. Eine Wiederherstellung ist nicht garantiert.',
    'Diskteki dosyalar etkilenir. Kurtarma garantisi yoktur.');
  if (!await askConfirm({ title, message: [caution, '', ...paths].join('\n'), danger: true,
    confirmText: filmText('Move to Recycle Bin', 'In den Papierkorb', 'Geri Dönüşüm Kutusuna taşı') })) {
    return { ok: false, cancelled: true, message: filmText('Cancelled', 'Abgebrochen', 'İptal edildi') };
  }
  let moved = 0;
  try {
    for (const { input } of plans) {
      const result = await api('/api/cinema/delete', input);
      moved += result?.moved || 0;
      if (!result?.ok || result.preview) return { ok: false, message: result?.message || 'Removal stopped.', moved };
    }
    return { ok: true, moved, message: filmText('Files removed from library', 'Dateien aus Bibliothek entfernt', 'Kitaplıktan kaldırılan dosyalar') + ' · ' + moved };
  } finally {
    await loadFilms(true, false);
  }
}
