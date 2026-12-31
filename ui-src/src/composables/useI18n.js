import { computed, watch } from 'vue';
import { useViewPref } from '../utils/viewPrefs';

let EXTENDED_PHRASES = { tr: null, de: null };
let EXTENDED_PATTERNS = { tr: null, de: null };
let extendedCatalogPromises = { tr: null, de: null };
let _phraseLookupCache = { tr: null, de: null };

function invalidatePhraseLookupCache() {
  _phraseLookupCache = { tr: null, de: null };
}

export function ensureExtendedCatalogLoaded(lang) {
  const target = lang || 'en';
  if (target !== 'tr' && target !== 'de') return Promise.resolve(false);
  if (EXTENDED_PHRASES[target] && EXTENDED_PATTERNS[target]) return Promise.resolve(true);
  if (!extendedCatalogPromises[target]) {
    const loader = target === 'tr'
      ? import('../locales/i18nCatalogTr')
      : import('../locales/i18nCatalogDe');
    extendedCatalogPromises[target] = loader
      .then((mod) => {
        if (target === 'tr') {
          EXTENDED_PHRASES.tr = mod.EXTENDED_PHRASES_TR || null;
          EXTENDED_PATTERNS.tr = mod.EXTENDED_PATTERNS_TR || null;
        } else {
          EXTENDED_PHRASES.de = mod.EXTENDED_PHRASES_DE || null;
          EXTENDED_PATTERNS.de = mod.EXTENDED_PATTERNS_DE || null;
        }
        invalidatePhraseLookupCache();
        if ((uiLang.value || 'en') !== 'en') {
          sweepDomTranslations();
        }
        return true;
      })
      .catch(() => {
        extendedCatalogPromises[target] = null;
        return false;
      });
  }
  return extendedCatalogPromises[target];
}

export const SUPPORTED_UI_LANGS = [
  { code: 'en', short: 'EN', label: 'English', nativeLabel: 'English' },
  { code: 'tr', short: 'TR', label: 'Turkish', nativeLabel: 'Türkçe' },
  { code: 'de', short: 'DE', label: 'German', nativeLabel: 'Deutsch' }
];

function detectInitialLanguage() {
  try {
    const saved = localStorage.getItem('ucc_vp_app_uiLang');
    if (saved) {
      const parsed = JSON.parse(saved);
      if (['en', 'tr', 'de'].includes(parsed)) return parsed;
    }
  } catch {}
  try {
    const nav = (navigator.language || navigator.userLanguage || 'en').toLowerCase();
    if (nav.startsWith('tr')) return 'tr';
    if (nav.startsWith('de')) return 'de';
  } catch {}
  return 'en';
}

export const uiLang = useViewPref('app', 'uiLang', detectInitialLanguage());
export const SUPPORTED_LANGS = SUPPORTED_UI_LANGS;
export const currentLang = uiLang;

export function setAppLanguage(code) {
  if (['en', 'tr', 'de'].includes(code)) {
    setUiLanguage(code);
  }
}

export const DICT = {
  en: {
    'brand.cockpit': 'Power Cockpit',
    'brand.streamlined': 'Streamlined Cockpit',
    'top.search': 'Search…',
    'top.undo': 'Undo',
    'top.layout': 'Layout & Themes',
    'top.downloads': 'Downloads',
    'top.osd': 'FPS Overlay',
    'top.capture': 'Rec & Notes',
    'top.desk': 'Desk',
    'top.tv': 'TV Mode',
    'top.display': 'Display',
    'top.langTitle': 'Switch App Language (English / Türkçe / Deutsch)',
    'top.manual': 'Manual',
    'top.maintenance': 'Maintenance Notice',
    'nav.group.home': 'Home',
    'nav.group.entertainment': 'Entertainment',
    'nav.group.hardware': 'Hardware',
    'nav.group.system': 'System',
    'nav.group.custom': 'Custom Pin Order',
    'nav.tab-overview': 'Home & Scenes',
    'nav.tab-quick': 'Quick & Continue',
    'nav.tab-assistant': 'AI Assistant',
    'nav.tab-friends': 'Friends & Party',
    'nav.tab-brain': 'Insights & Stats',
    'nav.tab-games': 'Games',
    'nav.tab-cinema': 'Movies',
    'nav.tab-tvseries': 'TV Series',
    'nav.tab-music': 'Music',
    'nav.tab-collections': 'Collections & Lists',
    'nav.tab-downloads': 'Downloads & Queue',
    'nav.tab-perf': 'Performance & Benchmarks',
    'nav.tab-drivers': 'Drivers & System Updates',
    'nav.tab-displays': 'Displays & TV',
    'nav.tab-audio': 'Audio & Mic',
    'nav.tab-devices': 'Devices & Input',
    'nav.tab-cleanup': 'Storage & Cleanup',
    'nav.tab-setup': 'Setup & Portability',
    'nav.tab-customize': 'Customization & Automations',
    'nav.tab-doctor': 'Diagnostics & Rollback',
    'nav.tab-system': 'Setup & Portability',
    'nav.tab-manual': 'Help & Manual',
    'confirm.defaultTitle': 'Please Confirm Action',
    'confirm.ok': 'Confirm',
    'confirm.cancel': 'Cancel',
    'ribbon.expand': 'Expand Studio Controls',
    'ribbon.collapse': 'Collapse Studio Controls',
    'dock.play': 'Play',
    'dock.resume': 'Resume',
    'dock.autotune': 'Auto-Tune',
    'dock.party': 'Party',
    'dock.dossier': 'Details',
    'dock.cast': 'Wi-Fi TV',
    'dock.preflight': 'Health Check',
    'dock.collection': 'Add to Collection',
    'dock.folder': 'Open File Location',
    'common.clearFilters': 'Clear All Filters',
    'common.semanticMatch': 'Semantic Match',
    'common.loadMore': 'Load More',
    'common.showAll': 'Show All',
    'common.refresh': 'Refresh',
    'common.apply': 'Apply',
    'common.revert': 'Revert',
    'common.enabled': 'Enabled',
    'common.disabled': 'Disabled',
    'common.installed': 'Installed',
    'common.notInstalled': 'Not Installed',
    'common.online': 'Online',
    'common.offline': 'Offline',
    'music.karaoke': 'Karaoke & Lyrics',
    'music.vocals': 'Original Vocals',
    'music.instrumental': 'Instrumental',
    'music.lossless': 'Lossless',
    'voice.speak': 'Speak',
    'voice.stop': 'Stop Voice',
    'voice.test': 'Test Voice',
    'voice.autoSpeak': 'Auto-Speak Voice Replies',
    'voice.autoSend': 'Auto-Send Voice',
    'voice.transcribing': 'Transcribing…',
    'cinema.autoSyncDub': 'Auto-Sync Dub Audio Delay',
    'cinema.subtitles': 'Subtitles',
    'cinema.dubbing': 'Dubbing',
    'cinema.cast': 'Directors & Cast',
    'games.optiscalerStudio': 'Advanced OptiScaler Studio',
    'games.antiCheatAudit': 'Anti-Cheat & Signature Audit',
    'games.depotSizes': 'Depot & Bloat Sizes',
    'events.allApplied': 'All Applied & Feed',
    'events.popupToggles': 'Pop-Up Toggles & Test',
    'events.reverted': 'Reverted ✓',
    'audio.autoEq': 'AutoEq Harman Parametric EQ',
    'audio.mirrorGroup': 'Output Mirror Group',
    'audio.inputMix': 'Input & Mic Mix Router',
    'display.hdr': 'HDR Calibration & Peak Nits',
    'display.smartTv': 'Smart TV & Wireless Cast',
    'party.watchTogether': 'Watch Together',
    'party.playTogether': 'Play Together',
    'updater.checkUpdates': 'Check Updates & DRM-Free Patcher',
    'cleanup.storageManager': 'Storage Manager & Data Cleanup',
    'discover.autoScrollOn': '∞ Auto-Scroll: ON',
    'discover.autoScrollOff': '∞ Auto-Scroll: OFF',
    'dl.downloading': 'Downloading…',
    'dl.paused': 'Paused',
    'dl.cancelAll': 'Cancel All'
  },
  tr: {
    'brand.cockpit': 'Tam Güç Kokpiti',
    'brand.streamlined': 'Sade Kokpit',
    'top.search': 'Ara…',
    'top.undo': 'Geri Al',
    'top.layout': 'Düzen ve Temalar',
    'top.downloads': 'İndirmeler',
    'top.osd': 'FPS Göstergesi',
    'top.capture': 'Kayıt ve Notlar',
    'top.desk': 'Masa',
    'top.tv': 'TV Modu',
    'top.display': 'Ekran',
    'top.langTitle': 'Uygulama Dilini Değiştir (English / Türkçe / Deutsch)',
    'top.manual': 'Kılavuz',
    'top.maintenance': 'Bakım Duyurusu',
    'nav.group.home': 'Ana Menü',
    'nav.group.entertainment': 'Eğlence ve Medya',
    'nav.group.hardware': 'Donanım',
    'nav.group.system': 'Sistem',
    'nav.group.custom': 'Özel Sıralama',
    'nav.tab-overview': 'Ana Sayfa ve Sahneler',
    'nav.tab-quick': 'Hızlı Devam Et',
    'nav.tab-assistant': 'Yapay Zeka Asistanı',
    'nav.tab-friends': 'Arkadaşlar ve Parti',
    'nav.tab-brain': 'İstatistik ve Analiz',
    'nav.tab-games': 'Oyunlar',
    'nav.tab-cinema': 'Filmler',
    'nav.tab-tvseries': 'Diziler',
    'nav.tab-music': 'Müzik',
    'nav.tab-collections': 'Koleksiyonlar ve Listeler',
    'nav.tab-downloads': 'İndirmeler ve Kuyruk',
    'nav.tab-perf': 'Performans ve Testler',
    'nav.tab-drivers': 'Sürücüler ve Güncellemeler',
    'nav.tab-displays': 'Ekranlar ve TV',
    'nav.tab-audio': 'Ses ve Mikrofon',
    'nav.tab-devices': 'Cihazlar ve Kumanda',
    'nav.tab-cleanup': 'Depolama ve Temizlik',
    'nav.tab-setup': 'Kurulum ve Taşınabilirlik',
    'nav.tab-customize': 'Özelleştirme ve Otomasyon',
    'nav.tab-doctor': 'Tanılama ve Geri Alma',
    'nav.tab-system': 'Kurulum ve Taşınabilirlik',
    'nav.tab-manual': 'Yardım ve Kılavuz',
    'confirm.defaultTitle': 'İşlemi Onaylayın',
    'confirm.ok': 'Onayla',
    'confirm.cancel': 'İptal',
    'ribbon.expand': 'Stüdyo Araçlarını Aç',
    'ribbon.collapse': 'Stüdyo Araçlarını Daralt',
    'dock.play': 'Oynat',
    'dock.resume': 'Devam Et',
    'dock.autotune': 'Otomatik Ayarla',
    'dock.party': 'Birlikte İzle/Oyna',
    'dock.dossier': 'Detaylar',
    'dock.cast': 'Wi-Fi TV Yayını',
    'dock.preflight': 'Sağlık Kontrolü',
    'dock.collection': 'Koleksiyona Ekle',
    'dock.folder': 'Dosya Konumunu Aç',
    'common.clearFilters': 'Tüm Filtreleri Temizle',
    'common.semanticMatch': 'Anlamsal Eşleşme',
    'common.loadMore': 'Daha Fazla Yükle',
    'common.showAll': 'Tümünü Göster',
    'common.refresh': 'Yenile',
    'common.apply': 'Uygula',
    'common.revert': 'Geri Al',
    'common.enabled': 'Etkin',
    'common.disabled': 'Devre Dışı',
    'common.installed': 'Yüklü',
    'common.notInstalled': 'Yüklü Değil',
    'common.online': 'Çevrimiçi',
    'common.offline': 'Çevrimdışı',
    'music.karaoke': 'Karaoke ve Şarkı Sözleri',
    'music.vocals': 'Orijinal Vokal',
    'music.instrumental': 'Enstrümantal',
    'music.lossless': 'Kayıpsız (FLAC)',
    'voice.speak': 'Konuş',
    'voice.stop': 'Sesi Durdur',
    'voice.test': 'Sesi Test Et',
    'voice.autoSpeak': 'Sesli Yanıtları Otomatik Oku',
    'voice.autoSend': 'Sesi Otomatik Gönder',
    'voice.transcribing': 'Metne Çevriliyor…',
    'cinema.autoSyncDub': 'Dublaj Gecikmesini Otomatik Eşitle',
    'cinema.subtitles': 'Altyazılar',
    'cinema.dubbing': 'Dublaj',
    'cinema.cast': 'Yönetmen ve Oyuncular',
    'games.optiscalerStudio': 'Gelişmiş OptiScaler Stüdyosu',
    'games.antiCheatAudit': 'Anti-Cheat ve İmza Denetimi',
    'games.depotSizes': 'Depo ve Boyut Analizi',
    'events.allApplied': 'Uygulananlar ve Akış',
    'events.popupToggles': 'Bildirim Ayarları ve Test',
    'events.reverted': 'Geri Alındı ✓',
    'audio.autoEq': 'AutoEq Harman Parametrik EQ',
    'audio.mirrorGroup': 'Çoklu Çıkış Yansıtma Grubu',
    'audio.inputMix': 'Mikrofon ve Giriş Mikseri',
    'display.hdr': 'HDR Kalibrasyonu ve Nit',
    'display.smartTv': 'Akıllı TV ve Kablosuz Yayın',
    'party.watchTogether': 'Birlikte İzle',
    'party.playTogether': 'Birlikte Oyna',
    'updater.checkUpdates': 'Güncelleme ve DRM-Free Yamalayıcı',
    'cleanup.storageManager': 'Depolama Yöneticisi ve Temizlik',
    'discover.autoScrollOn': '∞ Otomatik Kaydırma: AÇIK',
    'discover.autoScrollOff': '∞ Otomatik Kaydırma: KAPALI',
    'dl.downloading': 'İniyor…',
    'dl.paused': 'Duraklatıldı',
    'dl.cancelAll': 'Tümünü İptal Et'
  },
  de: {
    'brand.cockpit': 'Power-Cockpit',
    'brand.streamlined': 'Kompakt-Cockpit',
    'top.search': 'Suchen…',
    'top.undo': 'Rückgängig',
    'top.layout': 'Layout & Designs',
    'top.downloads': 'Downloads',
    'top.osd': 'FPS-Overlay',
    'top.capture': 'Aufnahme & Notizen',
    'top.desk': 'Schreibtisch',
    'top.tv': 'TV-Modus',
    'top.display': 'Bildschirm',
    'top.langTitle': 'App-Sprache wechseln (English / Türkçe / Deutsch)',
    'top.manual': 'Handbuch',
    'top.maintenance': 'Wartungshinweis',
    'nav.group.home': 'Start',
    'nav.group.entertainment': 'Unterhaltung',
    'nav.group.hardware': 'Hardware',
    'nav.group.system': 'System',
    'nav.group.custom': 'Eigene Reihenfolge',
    'nav.tab-overview': 'Start & Szenen',
    'nav.tab-quick': 'Schnell & Weiter',
    'nav.tab-assistant': 'KI-Assistent',
    'nav.tab-friends': 'Freunde & Party',
    'nav.tab-brain': 'Statistiken & Analyse',
    'nav.tab-games': 'Spiele',
    'nav.tab-cinema': 'Filme',
    'nav.tab-tvseries': 'Serien',
    'nav.tab-music': 'Musik',
    'nav.tab-collections': 'Sammlungen & Listen',
    'nav.tab-downloads': 'Downloads & Warteschlange',
    'nav.tab-perf': 'Leistung & Benchmarks',
    'nav.tab-drivers': 'Treiber & System-Updates',
    'nav.tab-displays': 'Bildschirme & TV',
    'nav.tab-audio': 'Audio & Mikrofon',
    'nav.tab-devices': 'Geräte & Eingabe',
    'nav.tab-cleanup': 'Speicher & Bereinigung',
    'nav.tab-setup': 'Setup & Portabilität',
    'nav.tab-customize': 'Anpassung & Automationen',
    'nav.tab-doctor': 'Diagnose & Rollback',
    'nav.tab-system': 'Setup & Portabilität',
    'nav.tab-manual': 'Hilfe & Handbuch',
    'confirm.defaultTitle': 'Aktion bestätigen',
    'confirm.ok': 'Bestätigen',
    'confirm.cancel': 'Abbrechen',
    'ribbon.expand': 'Studio-Werkzeuge öffnen',
    'ribbon.collapse': 'Studio-Werkzeuge einklappen',
    'dock.play': 'Starten',
    'dock.resume': 'Fortsetzen',
    'dock.autotune': 'Auto-Optimieren',
    'dock.party': 'Party / Co-Op',
    'dock.dossier': 'Details',
    'dock.cast': 'WLAN-TV-Stream',
    'dock.preflight': 'Start-Prüfung',
    'dock.collection': 'Zur Sammlung',
    'dock.folder': 'Ordner öffnen',
    'common.clearFilters': 'Alle Filter zurücksetzen',
    'common.semanticMatch': 'Semantischer Treffer',
    'common.loadMore': 'Mehr laden',
    'common.showAll': 'Alle anzeigen',
    'common.refresh': 'Aktualisieren',
    'common.apply': 'Anwenden',
    'common.revert': 'Zurücksetzen',
    'common.enabled': 'Aktiviert',
    'common.disabled': 'Deaktiviert',
    'common.installed': 'Installiert',
    'common.notInstalled': 'Nicht installiert',
    'common.online': 'Online',
    'common.offline': 'Offline',
    'music.karaoke': 'Karaoke & Songtexte',
    'music.vocals': 'Original-Gesang',
    'music.instrumental': 'Instrumental',
    'music.lossless': 'Verlustfrei (FLAC)',
    'voice.speak': 'Sprechen',
    'voice.stop': 'Stimme stoppen',
    'voice.test': 'Stimme testen',
    'voice.autoSpeak': 'Sprachantworten automatisch vorlesen',
    'voice.autoSend': 'Sprache automatisch senden',
    'voice.transcribing': 'Transkribiere…',
    'cinema.autoSyncDub': 'Synchro-Verzögerung automatisch anpassen',
    'cinema.subtitles': 'Untertitel',
    'cinema.dubbing': 'Synchronfassung',
    'cinema.cast': 'Regie & Besetzung',
    'games.optiscalerStudio': 'Erweitertes OptiScaler-Studio',
    'games.antiCheatAudit': 'Anti-Cheat- & Signaturprüfung',
    'games.depotSizes': 'Depot- & Speichergrößen',
    'events.allApplied': 'Alle Änderungen & Verlauf',
    'events.popupToggles': 'Pop-Up-Schalter & Test',
    'events.reverted': 'Zurückgesetzt ✓',
    'audio.autoEq': 'AutoEq Harman Parametrischer EQ',
    'audio.mirrorGroup': 'Ausgabe-Spiegelgruppe',
    'audio.inputMix': 'Eingangs- & Mikrofon-Mixer',
    'display.hdr': 'HDR-Kalibrierung & Spitzenhelligkeit',
    'display.smartTv': 'Smart-TV & WLAN-Streaming',
    'party.watchTogether': 'Zusammen anschauen',
    'party.playTogether': 'Zusammen spielen',
    'updater.checkUpdates': 'Updates & DRM-Free-Patcher',
    'cleanup.storageManager': 'Speicher-Manager & Bereinigung',
    'discover.autoScrollOn': '∞ Auto-Scroll: AN',
    'discover.autoScrollOff': '∞ Auto-Scroll: AUS',
    'dl.downloading': 'Lädt herunter…',
    'dl.paused': 'Pausiert',
    'dl.cancelAll': 'Alle abbrechen'
  }
};

// 280+ high-frequency UI headings, section titles, badges, buttons, audio/display/hardware/updater/party/AI labels across TR & DE
export const EXACT_PHRASES = {
  tr: {
    // Navigation & Core Headings
    'Ultimate Control Center': 'Ultimate Control Center',
    'Home & Scenes': 'Ana Sayfa ve Sahneler',
    'Quick & Continue': 'Hızlı Devam Et',
    'AI Assistant': 'Yapay Zeka Asistanı',
    'AI Copilot — Recommend, Research & Act Safely': 'Yapay Zeka Asistanı — Öner, Araştır ve Güvenle Uygula',
    'Friends & Party': 'Arkadaşlar ve Parti',
    'Insights & Stats': 'İstatistik ve Analiz',
    'Unified Music Hub': 'Birleşik Müzik Merkezi',
    'Audio, Voice & Mic Routing Studio': 'Ses, Konuşma ve Mikrofon Yönlendirme Stüdyosu',
    'Storage Manager, Cross-Drive Mover & Data Cleanup': 'Depolama Yöneticisi, Diskler Arası Taşıma ve Temizlik',
    'Vortex Mod Manager & NexusMods Integrated Studio': 'Vortex Mod Yöneticisi ve NexusMods Stüdyosu',
    'All Game Launchers, Steam Downloads & Hydra Hub': 'Tüm Oyun Başlatıcıları, Steam İndirmeleri ve Hydra Merkezi',
    'TV Series Library, Episode Tracker & Discover': 'Dizi Kütüphanesi, Bölüm Takibi ve Keşfet',
    'Discover & Acquire — Films, TV Series, Games & Music': 'Keşfet ve İndir — Filmler, Diziler, Oyunlar ve Müzik',
    'Live Events & All Applied Changes': 'Canlı Etkinlikler ve Uygulanan Tüm Değişiklikler',
    'Universal Finder — Tools, Hotkeys, Games, Films, Music & Settings': 'Evrensel Bulucu — Araçlar, Kısayollar, Oyunlar, Filmler, Müzik ve Ayarlar',

    // Tabs & Sub-Tabs
    'Library': 'Kütüphane',
    'Discover': 'Keşfet',
    'Discover & Deals': 'Keşfet ve Fırsatlar',
    'Discover & Acquire': 'Keşfet ve İndir',
    'Search & Acquire': 'Ara ve İndir',
    'FLAC Radio & Open Audio': 'FLAC Radyo ve Açık Ses',
    'Import': 'İçe Aktar',
    'Qobuz (Optional)': 'Qobuz (İsteğe Bağlı)',
    'Couple Lounge': 'Çift Dinleme Modu',
    'Karaoke & Lyrics': 'Karaoke ve Şarkı Sözleri',
    'Library (Local & Added)': 'Kütüphane (Yerel ve Eklenen)',
    'Co-Op, Multiplayer & Live Events': 'Co-Op, Çok Oyunculu ve Etkinlikler',
    'Updates & DLC': 'Güncellemeler ve DLC',
    'Mods & Workshop': 'Modlar ve Atölye',
    'Saves, Emulators & Sources': 'Kayıtlar, Emülatörler ve Kaynaklar',
    'Duplicates & Data Cleanup': 'Kopyalar ve Veri Temizliği',
    'Multi-Drive Manager & Game Mover': 'Çoklu Disk Yöneticisi ve Oyun Taşıyıcı',
    'Steam Depot Disk Analyzer': 'Steam Depo Disk Analizi',
    'Downloads Queue': 'İndirme Kuyruğu',
    'All Tools Directory': 'Tüm Araçlar Dizini',
    'Group & Mix Studio': 'Grup ve Miks Stüdyosu',
    'Per-App & Nucleus Split': 'Uygulama Bazlı ve Bölünmüş Ses',
    'EQ, 3D Surround & Mic DSP': 'EQ, 3D Çevresel Ses ve Mikrofon DSP',
    'Game Recording & Clips': 'Oyun Kaydı ve Klipler',
    'Pinned Notes & Timer': 'Sabit Notlar ve Zamanlayıcı',
    'Storage Drive Mover': 'Diskler Arası Oyun Taşıyıcı',
    'Steam Input & Radial': 'Kontrolcü Tuş Atama ve Radyal Menü',
    'Workshop, Verify & Launch Args': 'Atölye, Dosya Doğrulama ve Başlatma',
    'Dynamic Smart Collections': 'Dinamik Akıllı Koleksiyonlar',
    'Remote Play & Sunshine': 'Uzaktan Oynama ve Sunshine',
    'Replay, Deals & Servers': 'Özet, İndirimler ve Sunucular',
    '1. Play & Overview': '1. Oyna ve Genel Bakış',
    '2. Graphics, HDR & FPS': '2. Grafik, HDR ve FPS',
    '3. Mods, Workshop, DLC & Verify': '3. Mod, Atölye, DLC ve Doğrulama',
    '4. Controller, Notes, Saves & Move': '4. Kumanda, Notlar, Kayıt ve Taşıma',
    'Per-Game Multi-Store DLC Explorer': 'Oyun Bazlı Çoklu Mağaza DLC Gezgini',
    'Official Free DLC Claimer': 'Resmi Ücretsiz DLC Toplayıcı',
    'Anti-Cheat & Authenticode DLL Audit': 'Anti-Cheat ve Dijital İmza Denetimi',
    'Depot & DLC Disk-Space Analyzer': 'Depo ve DLC Disk Alanı Analizi',
    'Pop-Up Toggles & Test': 'Bildirim Ayarları ve Test',

    // Common Buttons & Actions
    'Play': 'Oynat',
    'Resume': 'Devam Et',
    'Start Over': 'Baştan Başla',
    'Install': 'Yükle',
    'Download': 'İndir',
    'Stream': 'Dinle / İzle',
    'Preview': 'Önizle',
    'Pause': 'Duraklat',
    'Pause All': 'Tümünü Duraklat',
    'Resume All': 'Tümünü Sürdür',
    'Cancel': 'İptal',
    'Cancel All': 'Tümünü İptal Et',
    'Clear Finished': 'Tamamlananları Temizle',
    'Remove': 'Kaldır',
    'Delete': 'Sil',
    'Delete Film': 'Filmi Sil',
    'Move to Recycle Bin': 'Geri Dönüşüm Kutusuna Taşı',
    'Recycle': 'Geri Dönüşüme Gönder',
    'Safe Uninstall': 'Güvenli Kaldır',
    'Save': 'Kaydet',
    'Apply': 'Uygula',
    'Reset': 'Sıfırla',
    'Reset Defaults': 'Varsayılanlara Sıfırla',
    'Close': 'Kapat',
    '✕ Close': '✕ Kapat',
    'Open': 'Aç',
    'Open Folder': 'Klasörü Aç',
    'Folder': 'Klasör',
    'Refresh': 'Yenile',
    'Rescan': 'Yeniden Tara',
    '↻ Rescan All': '↻ Tümünü Yeniden Tara',
    'Rescan All Drives': 'Tüm Diskleri Tara',
    'Rescan SSDs': 'Diskleri Yeniden Tara',
    'Deep Scan Archive HDD': 'Arşiv HDD Derin Tarama',
    'Search': 'Ara',
    'Browse': 'Gözat',
    'Browse…': 'Gözat…',
    'Change Folder…': 'Klasör Değiştir…',
    'Copy': 'Kopyala',
    'Edit': 'Düzenle',
    'Select All': 'Tümünü Seç',
    'Clear': 'Temizle',
    'Clear All Filters': 'Tüm Filtreleri Temizle',
    'Clear Chat': 'Sohbeti Temizle',
    'Send': 'Gönder',
    'Working…': 'Çalışıyor…',
    'Load More': 'Daha Fazla Yükle',
    'Loading More…': 'Daha Fazla Yükleniyor…',
    'Top': 'Yukarı',

    // Games, Graphics & Modding
    'Play With Friends': 'Arkadaşlarla Oyna',
    'Play Together': 'Birlikte Oyna',
    'Watch Together': 'Birlikte İzle',
    'Add Game / ROMs': 'Oyun / ROM Ekle',
    'Check Updates': 'Güncellemeleri Denetle',
    'Check Updates & DRM-Free Patcher': 'Güncellemeler ve DRM-Free Yamalayıcı',
    'Anti-Cheat & Signature Audit': 'Anti-Cheat ve İmza Denetimi',
    'Depot & Bloat Sizes': 'Depo ve Boyut Analizi',
    '10-Foot Mode': 'TV Koltuk Modu',
    'Surprise Pick': 'Rastgele Seç',
    'Ask AI': 'Asistana Sor',
    'Ask AI Copilot →': 'Yapay Zekaya Sor →',
    'Poster Grid': 'Poster Görünümü',
    'Details Split': 'Detaylı Bölünmüş',
    'List / Table': 'Liste / Tablo',
    'No Grouping': 'Gruplama Yok',
    'Store / Platform': 'Mağaza / Platform',
    'Completion Status': 'Tamamlanma Durumu',
    'Primary Genre': 'Ana Tür',
    'Release Year': 'Çıkış Yılı',
    'Developer': 'Geliştirici',
    'Install State': 'Kurulum Durumu',
    'Bulk Edit': 'Toplu Düzenle',
    'Bulk Edit Films': 'Filmleri Toplu Düzenle',
    'Scan Folder': 'Klasör Tara',
    'Auto-Tune & Launch Now': 'Otomatik Ayarla ve Başlat',
    'Inspect Recipe': 'Tarifi İncele',
    'Hardware Recipe': 'Donanım Tarifi',
    'Preflight Check': 'Ön Sağlık Kontrolü',
    '1-Click Fix & Re-Verify': 'Tek Tıkla Onar ve Doğrula',
    'Open 4-Tab Game Dossier': 'Oyun Stüdyosunu Aç',
    'Watch HD Trailer': 'HD Fragman İzle',
    'Hide Trailer': 'Fragmanı Gizle',
    'Verify Steam Files': 'Steam Dosyalarını Doğrula',
    'Direct Modded Play': 'Modlu Doğrudan Başlat',
    'Vulkan Mode': 'Vulkan Modu',
    'Save Caps': 'FPS Sınırlarını Kaydet',
    '▸ Advanced OptiScaler Studio': '▸ Gelişmiş OptiScaler Stüdyosu',
    '▾ Hide Advanced OptiScaler': '▾ Gelişmiş OptiScaler Gizle',
    'Apply OptiScaler Studio': 'OptiScaler Ayarlarını Uygula',
    'Preview Best Settings': 'En İyi Ayarları Önizle',
    'Apply Best Settings (1 Backup)': 'En İyi Ayarları Uygula (Yedekli)',
    'Undo Last Tune': 'Son Ayarı Geri Al',
    'Undo Upscaler': 'Ölçekleyiciyi Geri Al',
    'Enable': 'Etkinleştir',
    'Disable': 'Devre Dışı Bırak',
    'Enable All': 'Tümünü Etkinleştir',
    'Disable All': 'Tümünü Devre Dışı Bırak',
    'Claim Free': 'Ücretsiz Al',
    'Claim': 'Talep Et',
    'Deal': 'Fırsat',
    'Sources': 'Kaynaklar',
    'Deploy': 'Kur / Dağıt',
    'Deploy Archive': 'Arşivi Kur',
    'Auto-Install NXM': 'NXM Otomatik Kur',
    'Refresh Mods': 'Modları Yenile',
    'Installed on Disk': 'Diskte Yüklü',
    'Has Staged Mods': 'Kurulu Modu Var',
    'Hide Already Owned': 'Sahip Olunanları Gizle',
    'Refresh Live Feeds': 'Canlı Akışları Yenile',

    // Completion & Taste Statuses
    'Not Played': 'Oynanmadı',
    'Plan to Play': 'Oynanacak',
    'Playing': 'Oynanıyor',
    'Played': 'Oynandı',
    '✓ Beaten': '✓ Bitirildi',
    '★ 100% Completed': '★ %100 Tamamlandı',
    'On Hold': 'Beklemede',
    'Abandoned': 'Bırakıldı',
    'Love': 'Bayıldım',
    'Like': 'Beğendim',
    'Dislike': 'Beğenmedim',
    '★ Favorites': '★ Favoriler',
    'Couch Co-Op': 'Koltuk Co-Op',

    // Movies, TV, Subtitles & Dubbing
    'All Media': 'Tüm Medya',
    'Movies': 'Filmler',
    'Films': 'Filmler',
    'TV Series': 'Diziler',
    'Games': 'Oyunlar',
    'Music': 'Müzik',
    'Roulette': 'Film Ruleti',
    'Spin Again!': 'Tekrar Çevir!',
    'Missing .SRT': 'Eksik Altyazı (.SRT)',
    'Last Watched': 'Son İzlenen',
    'Started': 'Başlandı',
    'Started / Not Finished': 'Başlandı / Bitmedi',
    'Not Started': 'Başlanmadı',
    'Finished': 'Bitirildi',
    'Finished / Watched': 'Bitirildi / İzlendi',
    '✓ Watched': '✓ İzlendi',
    '♥ Watchlist': '♥ İzleme Listesi',
    'Save Scores & Notes': 'Puanları ve Notları Kaydet',
    'Directors & Cast (Roles + Photos)': 'Yönetmen ve Oyuncular (Roller + Fotoğraflar)',
    'Refresh Cast': 'Oyuncuları Yenile',
    'Auto-Optimal Play': 'Otomatik En İyi Oynat',
    'Cast to TV (Wi-Fi)': 'TV\'ye Yansıt (Wi-Fi)',
    'Customize Recipe': 'Tarifi Özelleştir',
    'Subtitles & Dubbing (Dublaj) Studio': 'Altyazı ve Dublaj Stüdyosu',
    'Auto-Fetch .SRT Online': 'Çevrimiçi .SRT Bul',
    '+ Import .SRT / .ZIP File': '+ .SRT / .ZIP Dosyası Ekle',
    '✦ Generate Turbo / Whisper .SRT': '✦ Turbo / Whisper ile .SRT Üret',
    'Detect Voice Drift': 'Ses Kaymasını Algıla',
    'Apply Shift': 'Kaydırmayı Uygula',
    'Undo Shift': 'Kaydırmayı Geri Al',
    'Auto-Sync Dub Audio Delay': 'Dublaj Gecikmesini Otomatik Eşitle',
    'Play With Dub': 'Dublajla Oynat',
    'Merge Into MKV (Lossless)': 'MKV İçine Göm (Kayıpsız)',
    'Alternate Cuts': 'Alternatif Kurgular',
    'Save Engine, Audio & Text': 'Oynatıcı, Ses ve Altyazıyı Kaydet',

    // Music, Jukebox & Karaoke
    'All Sources': 'Tüm Kaynaklar',
    'Lossless Only': 'Sadece Kayıpsız (FLAC)',
    'Analyze Gently': 'Nazikçe Analiz Et (BPM/Ton)',
    'Random': 'Rastgele Çal',
    'Original Vocals': 'Orijinal Vokal',
    'Instrumental': 'Enstrümantal',
    'Instrumental ♪': 'Enstrümantal ♪',
    'Mixing…': 'Ayrıştırılıyor…',
    'Time-Synced LRC': 'Zaman Eşlemeli LRC',
    'Plain Lyrics': 'Düz Şarkı Sözü',
    'Edit / Paste .LRC': '.LRC Düzenle / Yapıştır',
    'Cancel Edit': 'Düzenlemeyi İptal Et',
    'Save Offline .LRC Lyrics': 'Çevrimdışı .LRC Kaydet',
    'Choose Quality': 'Kalite Seç',

    // AI & Voice Copilot
    'Speak': 'Konuş',
    'Stop Voice': 'Sesi Durdur',
    'Test Voice': 'Sesi Test Et',
    'Transcribing…': 'Metne Çevriliyor…',
    'Auto-Send Voice': 'Sesi Otomatik Gönder',
    'Auto-Speak Voice Replies': 'Sesli Yanıtları Otomatik Oku',
    'Web & PCGW Research': 'Web ve PCGW Araştırması',
    'Full Library & Rig Context': 'Tam Kütüphane ve Sistem Bağlamı',
    'Ask Before Acting (Safe)': 'Uygulamadan Önce Sor (Güvenli)',
    'Test Backend': 'Motoru Test Et',
    '1-Click Models': 'Tek Tıkla Modeller',
    'Hide Models': 'Modelleri Gizle',
    'Free VRAM (Stop)': 'VRAM Boşalt (Durdur)',
    'Accept & Run': 'Onayla ve Çalıştır',
    'Decline': 'Reddet',

    // Audio, Hardware, Popups & Badges
    'Semantic Match': 'Anlamsal Eşleşme',
    'Installed': 'Yüklü',
    'Not Installed': 'Yüklü Değil',
    'Unowned': 'Kütüphanede Yok',
    '✓ In Vault': '✓ Arşivde',
    '✓ Tracked': '✓ Takipte',
    'Reverted ✓': 'Geri Alındı ✓',
    'Pop-Ups ON': 'Bildirimler AÇIK',
    'Pop-Ups OFF': 'Bildirimler KAPALI',
    'Mute': 'Sessiz',
    'Muted': 'Sessizde',
    'Mute All': 'Tümünü Sustur',
    'Unmute All': 'Tüm Sesi Aç',
    'Mute Mic': 'Mikrofonu Sustur',
    'Unmute Mic': 'Mikrofonu Aç',
    'Stop Mirroring': 'Yansıtmayı Durdur',
    'Start / Update Input Mix': 'Giriş Miksini Başlat / Güncelle',
    'Stop Input Mix': 'Giriş Miksini Durdur',
    'Save Current Mix Scene': 'Mevcut Ses Sahnesini Kaydet',
    'Apply Harman Parametric EQ': 'Harman Parametrik EQ Uygula',
    'Rollback Previous EQ': 'Önceki EQ\'ya Dön',
    'Apply Custom 4-Band EQ': 'Özel 4-Bant EQ Uygula',
    'Apply 3D Surround Room': '3D Çevresel Odayı Uygula',
    'Record & Play': 'Kaydet ve Dinle',
    '∞ Auto-Scroll: ON': '∞ Otomatik Kaydırma: AÇIK',
    '∞ Auto-Scroll: OFF': '∞ Otomatik Kaydırma: KAPALI',
    'Queue Link(s)': 'Bağlantıyı Kuyruğa Ekle',
    'Unlock & Install': 'Şifreyi Aç ve Kur',
    'Interactive Manual': 'Etkileşimli Kılavuz',
    'Interactive Manual & Guided Feature Studio': 'Etkileşimli Kılavuz ve Uygulamalı Özellik Stüdyosu',
    'Press F1 Anytime': 'Her Zaman F1',
    'Refresh Live State': 'Canlı Durumu Yenile',
    'Try It Live Right From Here': 'Buradan Canlı Deneyin',
    'Ask AI About This': 'Yapay Zekaya Sor',
    'Run Live Diagnostic Probe': 'Canlı Tanılama Testi Çalıştır'
  },
  de: {
    // Navigation & Core Headings
    'Ultimate Control Center': 'Ultimate Control Center',
    'Interactive Manual': 'Interaktives Handbuch',
    'Interactive Manual & Guided Feature Studio': 'Interaktives Handbuch & Geführtes Funktions-Studio',
    'Press F1 Anytime': 'Jederzeit F1 drücken',
    'Refresh Live State': 'Live-Status aktualisieren',
    'Try It Live Right From Here': 'Hier direkt live ausprobieren',
    'Ask AI About This': 'KI dazu fragen',
    'Run Live Diagnostic Probe': 'Live-Diagnosetest starten',
    'Home & Scenes': 'Start & Szenen',
    'Quick & Continue': 'Schnell & Weiter',
    'AI Assistant': 'KI-Assistent',
    'AI Copilot — Recommend, Research & Act Safely': 'KI-Copilot — Empfehlen, Recherchieren & Sicher Ausführen',
    'Friends & Party': 'Freunde & Party',
    'Insights & Stats': 'Statistiken & Analyse',
    'Unified Music Hub': ' Musik-Zentrale',
    'Audio, Voice & Mic Routing Studio': 'Audio-, Sprach- & Mikrofon-Routing-Studio',
    'Storage Manager, Cross-Drive Mover & Data Cleanup': 'Speicher-Manager, Laufwerks-Umzug & Datenbereinigung',
    'Vortex Mod Manager & NexusMods Integrated Studio': 'Vortex Mod Manager & NexusMods-Studio',
    'All Game Launchers, Steam Downloads & Hydra Hub': 'Alle Spiele-Launcher, Steam-Downloads & Hydra-Hub',
    'TV Series Library, Episode Tracker & Discover': 'Serienbibliothek, Episoden-Tracker & Entdecken',
    'Discover & Acquire — Films, TV Series, Games & Music': 'Entdecken & Laden — Filme, Serien, Spiele & Musik',
    'Live Events & All Applied Changes': 'Live-Ereignisse & Alle angewendeten Änderungen',
    'Universal Finder — Tools, Hotkeys, Games, Films, Music & Settings': 'Universalsuche — Werkzeuge, Hotkeys, Spiele, Filme, Musik & Einstellungen',

    // Tabs & Sub-Tabs
    'Library': 'Bibliothek',
    'Discover': 'Entdecken',
    'Discover & Deals': 'Entdecken & Angebote',
    'Discover & Acquire': 'Entdecken & Laden',
    'Search & Acquire': 'Suchen & Laden',
    'FLAC Radio & Open Audio': 'FLAC-Radio & Freies Audio',
    'Import': 'Importieren',
    'Qobuz (Optional)': 'Qobuz (Optional)',
    'Couple Lounge': 'Paar-Musik-Lounge',
    'Karaoke & Lyrics': 'Karaoke & Songtexte',
    'Library (Local & Added)': 'Bibliothek (Lokal & Gemerkt)',
    'Co-Op, Multiplayer & Live Events': 'Co-Op, Multiplayer & Events',
    'Updates & DLC': 'Updates & DLC',
    'Mods & Workshop': 'Mods & Workshop',
    'Saves, Emulators & Sources': 'Spielstände, Emulatoren & Quellen',
    'Duplicates & Data Cleanup': 'Duplikate & Datenbereinigung',
    'Multi-Drive Manager & Game Mover': 'Laufwerks-Manager & Spiele-Umzug',
    'Steam Depot Disk Analyzer': 'Steam-Depot-Speicheranalyse',
    'Downloads Queue': 'Download-Warteschlange',
    'All Tools Directory': 'Alle Werkzeuge',
    'Group & Mix Studio': 'Gruppen- & Mix-Studio',
    'Per-App & Nucleus Split': 'Pro-App-Routing & Split-Audio',
    'EQ, 3D Surround & Mic DSP': 'EQ, 3D-Surround & Mikrofon-DSP',
    'Game Recording & Clips': 'Spielaufnahme & Clips',
    'Pinned Notes & Timer': 'Angeheftete Notizen & Timer',
    'Storage Drive Mover': 'Laufwerks-Umzug',
    'Steam Input & Radial': 'Controller-Remapper & Radialmenü',
    'Workshop, Verify & Launch Args': 'Workshop, Dateiprüfung & Startoptionen',
    'Dynamic Smart Collections': 'Dynamische Smart-Sammlungen',
    'Remote Play & Sunshine': 'Remote Play & Sunshine',
    'Replay, Deals & Servers': 'Jahresrückblick, Deals & Server',
    '1. Play & Overview': '1. Spielen & Übersicht',
    '2. Graphics, HDR & FPS': '2. Grafik, HDR & FPS',
    '3. Mods, Workshop, DLC & Verify': '3. Mods, Workshop, DLC & Prüfung',
    '4. Controller, Notes, Saves & Move': '4. Controller, Notizen, Saves & Umzug',
    'Per-Game Multi-Store DLC Explorer': 'Multi-Store-DLC-Explorer pro Spiel',
    'Official Free DLC Claimer': 'Offizielle Gratis-DLCs sichern',
    'Anti-Cheat & Authenticode DLL Audit': 'Anti-Cheat- & Authenticode-DLL-Prüfung',
    'Depot & DLC Disk-Space Analyzer': 'Depot- & DLC-Speicherplatz-Analyse',
    'Pop-Up Toggles & Test': 'Pop-Up-Schalter & Test',

    // Common Buttons & Actions
    'Play': 'Starten',
    'Resume': 'Fortsetzen',
    'Start Over': 'Neu starten',
    'Install': 'Installieren',
    'Download': 'Herunterladen',
    'Stream': 'Streamen',
    'Preview': 'Vorschau',
    'Pause': 'Pause',
    'Pause All': 'Alle pausieren',
    'Resume All': 'Alle fortsetzen',
    'Cancel': 'Abbrechen',
    'Cancel All': 'Alle abbrechen',
    'Clear Finished': 'Fertige entfernen',
    'Remove': 'Entfernen',
    'Delete': 'Löschen',
    'Delete Film': 'Film löschen',
    'Move to Recycle Bin': 'In den Papierkorb verschieben',
    'Recycle': 'In Papierkorb',
    'Safe Uninstall': 'Sicher deinstallieren',
    'Save': 'Speichern',
    'Apply': 'Anwenden',
    'Reset': 'Zurücksetzen',
    'Reset Defaults': 'Standardwerte wiederherstellen',
    'Close': 'Schließen',
    '✕ Close': '✕ Schließen',
    'Open': 'Öffnen',
    'Open Folder': 'Ordner öffnen',
    'Folder': 'Ordner',
    'Refresh': 'Aktualisieren',
    'Rescan': 'Neu scannen',
    '↻ Rescan All': '↻ Alles neu scannen',
    'Rescan All Drives': 'Alle Laufwerke scannen',
    'Rescan SSDs': 'Laufwerke neu scannen',
    'Deep Scan Archive HDD': 'Archiv-HDD tiefenscannen',
    'Search': 'Suchen',
    'Browse': 'Durchsuchen',
    'Browse…': 'Durchsuchen…',
    'Change Folder…': 'Ordner ändern…',
    'Copy': 'Kopieren',
    'Edit': 'Bearbeiten',
    'Select All': 'Alle auswählen',
    'Clear': 'Leeren',
    'Clear All Filters': 'Alle Filter zurücksetzen',
    'Clear Chat': 'Chat leeren',
    'Send': 'Senden',
    'Working…': 'Arbeitet…',
    'Load More': 'Mehr laden',
    'Loading More…': 'Lädt mehr…',
    'Top': 'Nach oben',

    // Games, Graphics & Modding
    'Play With Friends': 'Mit Freunden spielen',
    'Play Together': 'Zusammen spielen',
    'Watch Together': 'Zusammen anschauen',
    'Add Game / ROMs': 'Spiel / ROM hinzufügen',
    'Check Updates': 'Updates prüfen',
    'Check Updates & DRM-Free Patcher': 'Updates & DRM-Free-Patcher',
    'Anti-Cheat & Signature Audit': 'Anti-Cheat- & Signaturprüfung',
    'Depot & Bloat Sizes': 'Depot- & Speichergrößen',
    '10-Foot Mode': 'TV-Couch-Modus',
    'Surprise Pick': 'Zufallswahl',
    'Ask AI': 'KI fragen',
    'Ask AI Copilot →': 'KI-Copilot fragen →',
    'Poster Grid': 'Poster-Raster',
    'Details Split': 'Detail-Ansicht',
    'List / Table': 'Liste / Tabelle',
    'No Grouping': 'Keine Gruppierung',
    'Store / Platform': 'Store / Plattform',
    'Completion Status': 'Fortschrittsstatus',
    'Primary Genre': 'Hauptgenre',
    'Release Year': 'Erscheinungsjahr',
    'Developer': 'Entwickler',
    'Install State': 'Installationsstatus',
    'Bulk Edit': 'Mehrfachauswahl',
    'Bulk Edit Films': 'Filme auswählen',
    'Scan Folder': 'Ordner scannen',
    'Auto-Tune & Launch Now': 'Auto-Optimieren & Starten',
    'Inspect Recipe': 'Profil prüfen',
    'Hardware Recipe': 'Hardware-Profil',
    'Preflight Check': 'Start-Diagnose',
    '1-Click Fix & Re-Verify': '1-Klick-Reparatur & Prüfung',
    'Open 4-Tab Game Dossier': 'Spiel-Dossier öffnen',
    'Watch HD Trailer': 'HD-Trailer ansehen',
    'Hide Trailer': 'Trailer ausblenden',
    'Verify Steam Files': 'Steam-Dateien überprüfen',
    'Direct Modded Play': 'Direkt mit Mods starten',
    'Vulkan Mode': 'Vulkan-Modus',
    'Save Caps': 'FPS-Limits speichern',
    '▸ Advanced OptiScaler Studio': '▸ Erweitertes OptiScaler-Studio',
    '▾ Hide Advanced OptiScaler': '▾ OptiScaler-Studio ausblenden',
    'Apply OptiScaler Studio': 'OptiScaler-Studio anwenden',
    'Preview Best Settings': 'Beste Einstellungen prüfen',
    'Apply Best Settings (1 Backup)': 'Beste Einstellungen anwenden (Backup)',
    'Undo Last Tune': 'Letzte Optimierung zurücknehmen',
    'Undo Upscaler': 'Upscaler zurücksetzen',
    'Enable': 'Aktivieren',
    'Disable': 'Deaktivieren',
    'Enable All': 'Alle aktivieren',
    'Disable All': 'Alle deaktivieren',
    'Claim Free': 'Gratis sichern',
    'Claim': 'Sichern',
    'Deal': 'Angebot',
    'Sources': 'Quellen',
    'Deploy': 'Bereitstellen',
    'Deploy Archive': 'Archiv installieren',
    'Auto-Install NXM': 'NXM automatisch installieren',
    'Refresh Mods': 'Mods aktualisieren',
    'Installed on Disk': 'Auf Laufwerk installiert',
    'Has Staged Mods': 'Mit aktiven Mods',
    'Hide Already Owned': 'Bereits im Besitz ausblenden',
    'Refresh Live Feeds': 'Live-Feeds aktualisieren',

    // Completion & Taste Statuses
    'Not Played': 'Ungespielt',
    'Plan to Play': 'Geplant',
    'Playing': 'Spiele gerade',
    'Played': 'Gespielt',
    '✓ Beaten': '✓ Durchgespielt',
    '★ 100% Completed': '★ 100 % Abgeschlossen',
    'On Hold': 'Pausiert',
    'Abandoned': 'Abgebrochen',
    'Love': 'Favorit',
    'Like': 'Gefällt mir',
    'Dislike': 'Nicht mein Fall',
    '★ Favorites': '★ Favoriten',
    'Couch Co-Op': 'Couch-Co-Op',

    // Movies, TV, Subtitles & Dubbing
    'All Media': 'Alle Medien',
    'Movies': 'Filme',
    'Films': 'Filme',
    'TV Series': 'Serien',
    'Games': 'Spiele',
    'Music': 'Musik',
    'Roulette': 'Film-Roulette',
    'Spin Again!': 'Noch einmal drehen!',
    'Missing .SRT': 'Fehlende .SRT',
    'Last Watched': 'Zuletzt gesehen',
    'Started': 'Begonnen',
    'Started / Not Finished': 'Begonnen / Offen',
    'Not Started': 'Ungesehen',
    'Finished': 'Beendet',
    'Finished / Watched': 'Beendet / Gesehen',
    '✓ Watched': '✓ Gesehen',
    '♥ Watchlist': '♥ Merkliste',
    'Save Scores & Notes': 'Wertungen & Notizen speichern',
    'Directors & Cast (Roles + Photos)': 'Regie & Besetzung (Rollen + Fotos)',
    'Refresh Cast': 'Besetzung aktualisieren',
    'Auto-Optimal Play': 'Optimal abspielen',
    'Cast to TV (Wi-Fi)': 'Auf TV streamen (WLAN)',
    'Customize Recipe': 'Profil anpassen',
    'Subtitles & Dubbing (Dublaj) Studio': 'Untertitel- & Synchron-Studio',
    'Auto-Fetch .SRT Online': '.SRT online suchen',
    '+ Import .SRT / .ZIP File': '+ .SRT / .ZIP importieren',
    '✦ Generate Turbo / Whisper .SRT': '✦ Turbo / Whisper-.SRT erzeugen',
    'Detect Voice Drift': 'Sprachversatz erkennen',
    'Apply Shift': 'Versatz anwenden',
    'Undo Shift': 'Versatz zurücknehmen',
    'Auto-Sync Dub Audio Delay': 'Synchro-Verzögerung automatisch anpassen',
    'Play With Dub': 'Mit Synchro abspielen',
    'Merge Into MKV (Lossless)': 'Verlustfrei in MKV einbetten',
    'Alternate Cuts': 'Alternative Schnittfassungen',
    'Save Engine, Audio & Text': 'Player, Audio & Untertitel speichern',

    // Music, Jukebox & Karaoke
    'All Sources': 'Alle Quellen',
    'Lossless Only': 'Nur Verlustfrei (FLAC)',
    'Analyze Gently': 'Schonend analysieren (BPM/Tonart)',
    'Random': 'Zufallswiedergabe',
    'Original Vocals': 'Original-Gesang',
    'Instrumental': 'Instrumental',
    'Instrumental ♪': 'Instrumental ♪',
    'Mixing…': 'Trenne Gesang…',
    'Time-Synced LRC': 'Synchronisierte LRC',
    'Plain Lyrics': 'Songtext',
    'Edit / Paste .LRC': '.LRC bearbeiten / einfügen',
    'Cancel Edit': 'Bearbeitung abbrechen',
    'Save Offline .LRC Lyrics': 'Offline-.LRC speichern',
    'Choose Quality': 'Qualität wählen',

    // AI & Voice Copilot
    'Speak': 'Sprechen',
    'Stop Voice': 'Stimme stoppen',
    'Test Voice': 'Stimme testen',
    'Transcribing…': 'Transkribiere…',
    'Auto-Send Voice': 'Sprache automatisch senden',
    'Auto-Speak Voice Replies': 'Sprachantworten automatisch vorlesen',
    'Web & PCGW Research': 'Web- & PCGW-Recherche',
    'Full Library & Rig Context': 'Bibliotheks- & Hardware-Kontext',
    'Ask Before Acting (Safe)': 'Vor Ausführung fragen (Sicher)',
    'Test Backend': 'Backend testen',
    '1-Click Models': '1-Klick-Modelle',
    'Hide Models': 'Modelle ausblenden',
    'Free VRAM (Stop)': 'VRAM freigeben (Stopp)',
    'Accept & Run': 'Bestätigen & Ausführen',
    'Decline': 'Ablehnen',

    // Audio, Hardware, Popups & Badges
    'Semantic Match': 'Semantischer Treffer',
    'Installed': 'Installiert',
    'Not Installed': 'Nicht installiert',
    'Unowned': 'Nicht im Besitz',
    '✓ In Vault': '✓ In Bibliothek',
    '✓ Tracked': '✓ Verfolgt',
    'Reverted ✓': 'Zurückgesetzt ✓',
    'Pop-Ups ON': 'Pop-Ups AN',
    'Pop-Ups OFF': 'Pop-Ups AUS',
    'Mute': 'Stumm',
    'Muted': 'Stummgeschaltet',
    'Mute All': 'Alle stummschalten',
    'Unmute All': 'Alle aktivieren',
    'Mute Mic': 'Mikro stumm',
    'Unmute Mic': 'Mikro aktivieren',
    'Stop Mirroring': 'Spiegelung stoppen',
    'Start / Update Input Mix': 'Eingangs-Mix starten / aktualisieren',
    'Stop Input Mix': 'Eingangs-Mix stoppen',
    'Save Current Mix Scene': 'Aktuelle Mix-Szene speichern',
    'Apply Harman Parametric EQ': 'Harman-EQ anwenden',
    'Rollback Previous EQ': 'Vorherigen EQ wiederherstellen',
    'Apply Custom 4-Band EQ': 'Eigenen 4-Band-EQ anwenden',
    'Apply 3D Surround Room': '3D-Surround-Raum anwenden',
    'Record & Play': 'Aufnehmen & Abspielen',
    '∞ Auto-Scroll: ON': '∞ Auto-Scroll: AN',
    '∞ Auto-Scroll: OFF': '∞ Auto-Scroll: AUS',
    'Queue Link(s)': 'Link(s) einreihen',
    'Unlock & Install': 'Entpacken & Installieren'
  }
};

// Additional hover tooltip, context menu, confirmation dialog & toast localization catalog
const EXTRA_UX_PHRASES = {
  tr: {
    // Hover Tooltip Titles & Tags
    'Info': 'Bilgi',
    'Home': 'Ana Sayfa',
    'AI': 'YZ',
    'Together': 'Birlikte',
    'Stats': 'İstatistik',
    'Cinema': 'Sinema',
    'TV': 'Dizi / TV',
    'Lists': 'Listeler',
    'Queue': 'Kuyruk',
    'Perf / Bench': 'Performans',
    'Drivers': 'Sürücüler',
    'Display': 'Ekran',
    'Audio': 'Ses',
    'Input': 'Giriş',
    'Storage': 'Depolama',
    'Setup': 'Kurulum',
    'Customize': 'Özelleştir',
    'Doctor': 'Tanılama',
    'Help / F1': 'Yardım / F1',
    'Stop': 'Durdur',
    'Retry': 'Yeniden Dene',
    'Undo': 'Geri Al',
    'Confirm': 'Onayla',
    'Paths': 'Konumlar',
    'Sync': 'Eşitle',
    'Jump': 'Git',
    'Move': 'Taşı',
    'Tune': 'Ayar',
    'Safe Scan': 'Güvenli Analiz',
    'Meta': 'Meta Veri',
    'Smart': 'Akıllı',
    'Filter': 'Filtre',
    'Done': 'Tamam',
    'Taste': 'Zevk Profili',
    'Hide': 'Gizle',
    'Update': 'Güncelle',
    'Launch': 'Başlat',
    'Web': 'Web',
    'On': 'Açık',
    'Off': 'Kapalı',
    'ON': 'AÇIK',
    'OFF': 'KAPALI',
    'Check': 'Denetle',
    'Format': 'Biçim',
    'Capture': 'Yakala',
    'Mode': 'Mod',
    'Tab': 'Sekme',
    'Diary': 'Günlük',
    'Add': 'Ekle',
    'Create': 'Oluştur',
    'Scan': 'Tarama',
    'Catalog': 'Katalog',
    'HUD': 'Gösterge',
    'Surround': 'Çevresel Ses',
    'Router': 'Yönlendirici',
    'Mixer': 'Mikser',
    'System': 'Sistem',
    'Power': 'Güç',
    'Steps': 'Adımlar',
    'Overlay': 'Katman',
    'Auto-Fix': 'Oto-Onarım',
    'Verify': 'Doğrula',
    'Safe': 'Güvenli',
    'Sensors': 'Sensörler',
    'Alert': 'Uyarı',
    'Local AI': 'Yerel YZ',
    'Chat': 'Sohbet',
    'Run': 'Çalıştır',
    'Models': 'Modeller',
    'Model': 'Model',
    'Scenes': 'Sahneler',
    'Studio': 'Stüdyo',
    'Safe Preview': 'Güvenli Önizleme',
    'Release': 'Paketle',
    'Share': 'Paylaş',
    'AI Engine': 'YZ Motoru',
    'Updates': 'Güncellemeler',
    'Couch UI': 'TV Arayüzü',
    'Layout': 'Düzen',
    'Status': 'Durum',
    'Missing': 'Eksik',
    'Recent': 'Yeni',
    'OK': 'Tamam',
    'Caution': 'Dikkat',
    'Bench': 'Test',
    'Video': 'Video',
    'Source': 'Kaynak',
    'Domain': 'Kategori',
    'Error': 'Hata',
    'Warning': 'Uyarı',
    'Engine': 'Motor',
    'Tier': 'Seviye',
    'Win': 'Artış',
    'Safety': 'Güvenlik',
    'Cause': 'Neden',
    'Window': 'Pencere',
    'Nav': 'Gezinme',
    'Order': 'Sıra',
    'Option': 'Seçenek',
    'Action': 'İşlem',
    'Metric': 'Ölçüm',
    'Slider': 'Kaydırıcı',
    'Toggle': 'Anahtar',
    'Selection': 'Seçim',
    'Toggle Setting': 'Ayarı Değiştir',
    'Games Hub': 'Oyun Merkezi',
    'Movies Library': 'Film Kütüphanesi',
    'TV Series Tracker': 'Dizi Takipçisi',
    'Music Hub': 'Müzik Merkezi',
    'Downloads & Open Media': 'İndirmeler ve Açık Medya',
    'Setup, Connections & Portability': 'Kurulum, Bağlantılar ve Taşınabilirlik',
    'Diagnostics, Doctor & Rollback': 'Tanılama, Doktor ve Geri Alma',
    'Help, Tools & Interactive Manual (F1)': 'Yardım, Araçlar ve Etkileşimli Kılavuz (F1)',
    'Help & Interactive Manual (F1)': 'Yardım ve Etkileşimli Kılavuz (F1)',
    'Minimize to Tray': 'Sistem Tepsisine Küçült',
    'Maximize / Restore': 'Tam Ekran / Önceki Boyut',
    'Back': 'Geri',
    'Forward': 'İleri',
    'Move Up': 'Yukarı Taşı',
    'Move Down': 'Aşağı Taşı',
    'Configure & Dossier': 'Yapılandır ve Detaylar',
    'Tune & Customize': 'Ayarla ve Özelleştir',
    'Favorite': 'Favori',
    'Collections & Labels': 'Koleksiyonlar ve Etiketler',
    'Watch & Play Together': 'Birlikte İzle ve Oyna',
    'Test Audio Chime': 'Ses Zili Testi',
    'Details & Info': 'Detaylar ve Bilgi',

    // Hover Tooltip Descriptions (hoverInfoCatalog.js)
    '1-click room, gaming, cinema & date-night presets with live rig status.': 'Canlı sistem durumuyla tek tıkla oda, oyun, sinema ve özel gece sahneleri.',
    'Resume games, films, TV & music from this month plus smart recommendations.': 'Bu ayki oyunlara, filmlere, dizilere ve müziklere kaldığınız yerden devam edin ve akıllı önerileri görün.',
    'Local llama.cpp Vulkan chatbot with live token streaming, UI jump pills & safe confirmed actions.': 'Canlı akış, hızlı gezinme düğmeleri ve onaylı güvenli işlemler sunan yerel llama.cpp Vulkan asistanı.',
    'Play Games Together (LAN Relay, Parity, Moonlight) & Watch Movies/TV Together (<40ms sync or P2P stream).': 'Arkadaşlarla birlikte oyun oynayın (LAN Relay, Parity, Moonlight) veya <40 ms senkron ile film/dizi izleyin.',
    'Playtime, watch diary, taste profile & disk space analytics across all libraries.': 'Tüm kütüphanelerde oynama süresi, izleme günlüğü, zevk profili ve disk alanı analizleri.',
    'Launch, optimize, mod & track Steam, Hydra & local PC games with auto-recipes.': 'Steam, Hydra ve yerel PC oyunlarını otomatik donanım tarifleriyle başlatın, optimize edin ve modlayın.',
    '4K/HDR/DoVi movie player, shaders, subtitles, Downloads scan & Taste matching.': '4K/HDR/DoVi film oynatıcı, gölgelendiriciler, altyazı/dublaj stüdyosu ve zevk eşleştirme.',
    'Episode progress, auto-detected Downloads folders, watched ticks & launch recipes.': 'Bölüm ilerlemesi, otomatik algılanan İndirilenler klasörleri, izlendi işaretleri ve oynatma tarifleri.',
    'Unified albums, songs, OSTs, downloads, BPM/key/mood tags & optional Qobuz.': 'Birleşik albümler, şarkılar, oyun müzikleri, indirmeler, BPM/ton/ruh hali etiketleri ve Qobuz.',
    'Custom cross-media lists, playlists & curated watch/play queues.': 'Oyun, film, dizi ve müzikler için özel koleksiyonlar, çalma listeleri ve izleme kuyrukları.',
    'Steam-style queue for Music, HTTP, qBittorrent, Game Updates & Open Archive Cinema / Lossless FLAC Radio.': 'Müzik, HTTP, qBittorrent, oyun güncellemeleri, Açık Arşiv Sineması ve FLAC Radyo için birleşik kuyruk.',
    'Before/After PresentMon 2.6 A/B Game Benchmarks, 15s Whole-PC Micro-Bench, GPU OC, Auto-Optimizer, Batch High-FPS, HWiNFO & 60 FPS OSD.': 'Önce/Sonra PresentMon 2.6 A/B oyun testleri, 15 sn PC testi, GPU hız aşırtma, Oto-Optimizasyon, HWiNFO ve 60 FPS OSD.',
    'Official Windows Update WHQL drivers, Microsoft Update Catalog .cab installer, Vendor Updaters, Device Manager diagnostics & WinGet upgrades.': 'Resmi Windows Update WHQL sürücüleri, Microsoft Update Kataloğu .cab kurucu, üretici araçları ve WinGet güncellemeleri.',
    'Desk OLED 4K 240 / 1080p 480 switch, LG TV HGiG, HDR nits & OLED protection.': 'Masa OLED 4K 240 / 1080p 480 geçişi, LG TV HGiG, HDR nit kalibrasyonu ve OLED koruma araçları.',
    'Stereo / 5.1 / 7.1 formats, HeSuVi virtual surround, dual-headset router & mic EQ.': 'Stereo / 5.1 / 7.1 ses biçimleri, HeSuVi sanal çevresel ses, çift kulaklık yönlendirici ve mikrofon EQ.',
    'Controllers, batteries, mice, keyboards, polling rates & connected USB hardware.': 'Kontrolcüler, pil seviyeleri, fare/klavye yoklama hızları ve bağlı tüm USB donanımları.',
    'Cross-drive game mover, Steam depot analyzer, duplicate media & safe orphan cache cleanup.': 'Diskler arası oyun taşıyıcı, Steam depo analizi, kopya medya bulucu ve güvenli önbellek temizliği.',
    '60s Setup Wizard, Companion Dependency Matrix, Vault Paths, Unified API Keys & Cloud Perks, Checkpoints, Diff Importer & Clean Friend .ZIP Builder.': '60 sn Kurulum Sihirbazı, yardımcı araç matrisi, kütüphane yolları, API anahtarları, yedek noktaları ve temiz Arkadaş .ZIP oluşturucu.',
    'Themes, Custom CSS, Cockpit/Streamlined Mode, EN/TR/DE Language, Sidebar/TopBar Layout, Profiles, Sound Themes, Global Hotkeys, Gamepad Chords, Remote & IF->THEN Rules.': 'Temalar, Özel CSS, Tam/Sade Kokpit modu, EN/TR/DE dil seçimi, düzen, profiller, ses temaları, kısayollar ve otomasyon kuralları.',
    '1-Click Master Heal & Verify, 6-Pillar Crash Doctor, 10-Probe BIST, Path & Shortcut Healer, Live RAM/Watcher Profiler, Undo Ledger, Pop-Up Policy & Self-Updater.': 'Tek tıkla tam onarım ve doğrulama, Çökme Doktoru, 10 adımlı BIST testi, yol onarıcı, Geri Alma Defteri ve bildirim ayarları.',
    '60s Setup Wizard, Companions, Connections, Portability & Friend Sharing.': '60 sn Kurulum Sihirbazı, yardımcı araçlar, bağlantılar, taşınabilirlik ve arkadaş paylaşımı.',
    '59-Tool Directory, Technical Pros/Cons Encyclopedia, 22 live chapters, Universal Rig Matrix, 12 playbooks, key/pad simulator & 20 diagnostic probes.': '59 araçlık dizin, teknik artı/eksi ansiklopedisi, 22 etkileşimli bölüm, donanım matrisi ve 20 canlı tanılama testi.',
    'Starts playback using the optimal display, audio & EQ recipe for this item.': 'Bu öğe için en uygun ekran, ses ve EQ tarifini kullanarak oynatmayı başlatır.',
    'Opens video playback with matched HDR/shader/subtitle & audio settings.': 'Eşleşen HDR, gölgelendirici, altyazı ve ses ayarlarıyla video oynatmayı açar.',
    'Continues paused download(s) or playback right where it left off.': 'Duraklatılan indirmeyi veya oynatmayı kaldığı yerden sürdürür.',
    'Pauses active download(s) or playback without losing progress.': 'Etkin indirmeyi veya oynatmayı ilerlemeyi kaybetmeden duraklatır.',
    'Stops the active task cleanly right away.': 'Etkin görevi hemen güvenli biçimde durdurur.',
    'Cancels the current action or closes this dialog without saving.': 'Geçerli işlemi iptal eder veya kaydetmeden pencereyi kapatır.',
    'Re-queues failed or incomplete files for another attempt.': 'Başarısız veya eksik dosyaları yeniden denemek üzere kuyruğa ekler.',
    'Removes this entry (files go to Recycle Bin when deleting local media).': 'Bu kaydı kaldırır (yerel medya silindiğinde dosyalar Geri Dönüşüm Kutusuna taşınır).',
    'Clears finished/log entries from the list without deleting downloaded files.': 'İndirilen dosyaları silmeden tamamlanan veya günlük kayıtlarını listeden temizler.',
    'Re-scans live state and updates counts, statuses, and disk files.': 'Canlı durumu yeniden tarar; sayıları, durumları ve disk dosyalarını günceller.',
    'Re-scans live sensors, statuses, and library data.': 'Canlı sensörleri, durumları ve kütüphane verilerini yeniden tarar.',
    'Saves these changes persistently to your local config file.': 'Bu değişiklikleri yerel yapılandırma dosyasına kalıcı olarak kaydeder.',
    'Applies the selected configuration right away.': 'Seçili yapılandırmayı hemen uygular.',
    'Reverts back to the previous snapshot or safe default state.': 'Önceki yedeğe veya güvenli varsayılan duruma geri döner.',
    'Closes this panel or modal.': 'Bu paneli veya pencereyi kapatır.',
    'Closes or dismisses this panel, modal, or entry.': 'Bu paneli, pencereyi veya kaydı kapatır.',
    'Confirms and closes this dialog.': 'Onaylar ve bu pencereyi kapatır.',
    'Copies this text, log, or command straight to your clipboard.': 'Bu metni, günlüğü veya komutu doğrudan panoya kopyalar.',
    'Copies text or diagnostics straight to your clipboard.': 'Metni veya tanılama bilgisini doğrudan panoya kopyalar.',
    'Hides window quietly to the Windows System Tray (Ctrl+Shift+Space).': 'Pencereyi sessizce Windows Sistem Tepsisine küçültür (Ctrl+Shift+Space).',
    'Toggles window between maximized fullscreen and desktop window.': 'Pencereyi tam ekran ile masaüstü pencere boyutu arasında değiştirir.',
    'Returns to the previous page in navigation history (Alt+Left).': 'Gezinme geçmişindeki önceki sayfaya döner (Alt+Sol).',
    'Moves forward in navigation history (Alt+Right).': 'Gezinme geçmişinde ileri gider (Alt+Sağ).',
    'Moves this item one position higher in order.': 'Bu öğeyi sıralamada bir basamak yukarı taşır.',
    'Moves this item one position lower in order.': 'Bu öğeyi sıralamada bir basamak aşağı taşır.',
    'Removes this item safely.': 'Bu öğeyi güvenli biçimde kaldırır.',
    'Opens this directory directly in Windows Explorer.': 'Bu klasörü doğrudan Windows Gezgini içinde açar.',
    'Opens full per-item optimization, mod, audio & metadata settings.': 'Öğe bazlı tam optimizasyon, mod, ses ve meta veri ayarlarını açar.',
    'Opens hardware, audio, or layout tuning controls.': 'Donanım, ses veya görünüm ince ayar kontrollerini açar.',
    'Toggles Favorite status for quick filtering and taste ranking.': 'Hızlı filtreleme ve zevk sıralaması için Favori durumunu değiştirir.',
    'Adds or edits custom collections and cross-media tags.': 'Özel koleksiyonları ve medya etiketlerini ekler veya düzenler.',
    'Opens Friends & Party sync for this title.': 'Bu içerik için Arkadaşlar ve Parti eşzamanlamasını açar.',
    'Plays a short stereo verification chime on this output.': 'Bu ses çıkışında kısa bir stereo doğrulama zili çalar.',
    'Opens detailed dossier and technical inspection.': 'Detaylı stüdyo sayfasını ve teknik incelemeyi açar.',
    'Opens Steam directly on its Downloads manager page.': 'Steam istemcisini doğrudan İndirmeler sayfasında açar.',
    'Opens Steam Downloads so you can trigger this pending game update.': 'Bekleyen oyun güncellemesini başlatmanız için Steam İndirmelerini açar.',
    'Opens this item’s detail page or info modal.': 'Bu öğenin detay sayfasını veya bilgi penceresini açar.',
    'Triggers Steam integrity verification for this game’s local files.': 'Bu oyunun yerel dosyaları için Steam bütünlük doğrulamasını başlatır.',
    'Opens Download Locations to set default drives/folders per media type.': 'Medya türüne göre varsayılan sürücü ve klasörleri seçmek için İndirme Konumlarını açar.',
    'Opens the native Windows folder picker to choose a destination path.': 'Hedef klasörü seçmek için yerel Windows klasör seçicisini açar.',
    'Adds the pasted direct http:// or https:// URL into the download queue.': 'Yapıştırılan doğrudan http:// veya https:// bağlantısını indirme kuyruğuna ekler.',
    'Saves v5.3 [WebUI] + No-Seed config and restarts qBittorrent on 127.0.0.1:8080.': 'WebUI + Sıfır-Seed yapılandırmasını kaydeder ve qBittorrent uygulamasını 127.0.0.1:8080 üzerinde yeniden başlatır.',
    'Configures qBittorrent localhost WebUI (port 8080) and No-Seed Auto-Remove.': 'qBittorrent yerel WebUI (port 8080) ve Sıfır-Seed otomatik kaldırma ayarını yapılandırır.',
    'Writes the selected folder as qBittorrent’s Default Save Path.': 'Seçili klasörü qBittorrent varsayılan kayıt yolu olarak ayarlar.',
    'Jumps straight to this item’s library section.': 'Doğrudan bu öğenin kütüphane bölümüne gider.',
    'Opens this file or folder directly in Windows Explorer.': 'Bu dosya veya klasörü doğrudan Windows Gezgini içinde açar.',
    'Moves this completed download cleanly into your main library folder.': 'Tamamlanan bu indirmeyi ana kütüphane klasörünüze düzenli şekilde taşır.',
    'Opens per-item display, Hz, GPU, audio format & EQ optimization settings.': 'Öğe bazlı ekran, Hz, GPU, ses biçimi ve EQ optimizasyon ayarlarını açar.',
    'Single-threaded, cooled-down audio scan for BPM, key, energy & mood tags.': 'BPM, ton, enerji ve ruh hali etiketleri için düşük yükte tek iş parçacıklı ses analizi yapar.',
    'Fetches missing metadata, ratings, genres, posters, or audio specs.': 'Eksik meta verileri, puanları, türleri, posterleri veya ses özelliklerini getirir.',
    'Builds a matching queue using this track’s BPM, key, energy & mood.': 'Bu parçanın BPM, ton, enerji ve ruh haline uygun akıllı bir çalma kuyruğu oluşturur.',
    'Opens extensive faceted filters (ratings, genres, codecs, moods, nudity, etc.).': 'Kapsamlı filtreleri (puanlar, türler, kodekler, ruh hali, içerik rehberi vb.) açar.',
    'Marks this item as finished so tracking & taste recommendations update.': 'Takip ve zevk önerilerinin güncellenmesi için bu öğeyi tamamlandı olarak işaretler.',
    'Saves positive feedback to personalize future recommendations.': 'Gelecekteki önerileri kişiselleştirmek için olumlu geri bildirim kaydeder.',
    'Records negative feedback or hides this item without deleting files.': 'Dosyaları silmeden olumsuz geri bildirim kaydeder veya bu öğeyi gizler.',
    'Shows items from every source/category without filtering.': 'Filtreleme olmadan tüm kaynak ve kategorilerdeki öğeleri gösterir.',
    'Filters or switches to the Music category.': 'Müzik kategorisine filtreler veya geçiş yapar.',
    'Filters or switches to the Movies category.': 'Filmler kategorisine filtreler veya geçiş yapar.',
    'Filters or switches to the TV Series category.': 'Diziler kategorisine filtreler veya geçiş yapar.',
    'Filters or switches to the Games category.': 'Oyunlar kategorisine filtreler veya geçiş yapar.',
    'Downloads and installs every missing utility listed here via WinGet.': 'Burada listelenen tüm eksik yardımcı araçları WinGet üzerinden indirir ve kurar.',
    'Installs this tool or update (Windows may ask for UAC confirmation).': 'Bu aracı veya güncellemeyi kurar (Windows yönetici onayı isteyebilir).',
    'Updates this package or driver to the latest available version.': 'Bu paketi veya sürücüyü mevcut en yeni sürüme günceller.',
    'Launches this utility directly from its installed path.': 'Bu yardımcı aracı kurulu olduğu konumdan doğrudan başlatır.',
    'Opens the vendor’s official page in your browser.': 'Üreticinin resmi sayfasını tarayıcınızda açar.',
    'Turns this feature or startup item on.': 'Bu özelliği veya başlangıç öğesini etkinleştirir.',
    'Turns this feature or startup item off.': 'Bu özelliği veya başlangıç öğesini devre dışı bırakır.',
    'Checks live sources for newer drivers or app versions.': 'Daha yeni sürücü veya uygulama sürümleri için canlı kaynakları denetler.',
    'Routes audio exclusively to this single output device.': 'Sesi yalnızca bu tek çıkış cihazına yönlendirir.',
    'Mirrors audio simultaneously to multiple outputs with independent delay/gain.': 'Bağımsız gecikme ve kazanç ayarıyla sesi aynı anda birden çok çıkışa yansıtır.',
    'Mutes or unmutes this audio output or microphone channel.': 'Bu ses çıkışını veya mikrofon kanalını susturur ya da açar.',
    'Switches device mix format to 2.0 Stereo (ideal for music & HeSuVi).': 'Cihaz ses biçimini 2.0 Stereo olarak ayarlar (müzik ve HeSuVi için idealdir).',
    'Requests 5.1 surround mix format if supported by the driver.': 'Sürücü destekliyorsa 5.1 çevresel ses biçimine geçer.',
    'Requests 7.1 surround mix format (falls back cleanly to 5.1 / 2.0 if rejected).': '7.1 çevresel ses biçimi ister (desteklenmiyorsa güvenle 5.1 / 2.0 biçimine döner).',
    'Targets the desk OLED monitor (4K 240 Hz / 1080p 480 Hz dual-mode).': 'Masaüstü OLED monitörü hedefler (4K 240 Hz / 1080p 480 Hz çift mod).',
    'Switches desk OLED to ultra-low-latency 1080p 480 Hz mode.': 'Masaüstü OLED monitörü ultra düşük gecikmeli 1080p 480 Hz moduna geçirir.',
    'Controls HDR peak luminance, tone-mapping, or OLED-safe subtitle calibration.': 'HDR tepe parlaklığını, ton eşlemeyi veya OLED dostu altyazı kalibrasyonunu yönetir.',
    'Applies Quiet Efficiency GPU profile (~260 W, quieter fan curve, Zero-RPM).': 'Sessiz Verimlilik GPU profilini uygular (~260 W, sessiz fan eğrisi, Zero-RPM).',
    'Applies Validated Max OC GPU profile (2650/2450 MHz, 1165 mV, +20% / 347 W).': 'Doğrulanmış Maks OC GPU profilini uygular (2650/2450 MHz, 1165 mV, +%20 / 347 W).',
    'Resets GPU clocks, voltage & power limit back to AMD factory defaults.': 'GPU saat hızlarını, voltajı ve güç sınırını AMD fabrika varsayılanlarına sıfırlar.',
    'Launches the optional Qobuz desktop app.': 'İsteğe bağlı Qobuz masaüstü uygulamasını başlatır.',
    'Opens live HWiNFO64 sensors, GPU OC profiles, CapFrameX & drivers.': 'Canlı HWiNFO64 sensörlerini, GPU profillerini, CapFrameX analizini ve sürücüleri açar.',
    'Opens the Omnibox (Ctrl+K) to jump anywhere or run any command by text.': 'Herhangi bir yere atlamak veya komut çalıştırmak için Evrensel Bulucuyu (Ctrl+K) açar.',
    'Captures a tone-mapped 4K HDR→SDR screenshot of the active display.': 'Etkin ekranın ton eşlemeli 4K HDR→SDR ekran görüntüsünü yakalar.',
    'Toggles or restores Windows Game Mode & low-latency background preset.': 'Windows Oyun Modunu ve düşük gecikmeli arka plan ayarını değiştirir.',
    'Shows entertainment started, played, watched, or listened to this month.': 'Bu ay başlanan, oynanan, izlenen veya dinlenen içerikleri gösterir.',
    'Shows entertainment activity from the rolling last 30 days.': 'Son 30 gündeki medya ve oyun etkinliklerini gösterir.',
    'Shows every unfinished game, film, TV show & music item to resume.': 'Kaldığınız yerden devam edebileceğiniz tüm yarım kalan içerikleri gösterir.',
    'Filters this list down to just that media type.': 'Listeyi yalnızca bu medya türüne göre filtreler.',
    'Shows taste profile affinities, recommendations & disk space breakdown.': 'Zevk profili yakınlıklarını, önerileri ve disk alanı dağılımını gösterir.',
    'ML taste scores, playtime trends & genre affinities for your PC games.': 'PC oyunlarınız için zevk puanları, oynama eğilimleri ve tür analizleri.',
    'ML taste scores, watch stats & genre/director affinities for films.': 'Filmler için zevk puanları, izleme istatistikleri ve tür/yönetmen analizleri.',
    'Searches online catalogs to discover and add new titles.': 'Yeni içerikler keşfetmek ve eklemek için çevrimiçi kataloglarda arama yapar.',
    'Searches catalogs with full IMDb/Steam-style filters & opens download options.': 'IMDb/Steam tarzı kapsamlı filtrelerle kataloglarda arama yapar ve indirme seçeneklerini açar.',
    'Switches to your local & added library view.': 'Yerel ve eklenen kütüphane görünümüne geçer.',
    'Opens your watched history, notes, scores & ML taste affinities.': 'İzleme geçmişinizi, notlarınızı, puanlarınızı ve zevk analizlerinizi açar.',
    'Picks a fun matching title randomly using your filters & taste data.': 'Filtrelerinize ve zevk verilerinize göre rastgele uyumlu bir içerik seçer.',
    'Configures dual-player split-screen layout with OLED & audio routing.': 'OLED ve ses yönlendirmesiyle iki oyunculu bölünmüş ekran düzenini yapılandırır.',
    'Re-detects connected Xbox/PlayStation controllers & battery levels.': 'Bağlı Xbox/PlayStation kontrolcülerini ve pil seviyelerini yeniden algılar.',
    'Launches Nucleus Co-Op for multi-instance local split-screen gaming.': 'Yerel bölünmüş ekran çoklu oyun için Nucleus Co-Op uygulamasını başlatır.',
    'Jumps to TV Series Discover to track a new show.': 'Yeni bir dizi takip etmek için Dizi Keşfet bölümüne gider.',
    'Opens your unified offline, OST & downloaded music library.': 'Birleşik çevrimdışı, OST ve indirilen müzik kütüphanenizi açar.',
    'Searches tracks/albums online and downloads directly in chosen quality.': 'Çevrimiçi parça/albüm arar ve seçilen kalitede doğrudan indirir.',
    'Imports music playlists/URLs from web apps, files, or streaming links.': 'Web uygulamalarından, dosyalardan veya akış bağlantılarından çalma listesi içe aktarır.',
    'Creates a custom cross-media collection or playlist.': 'Özel bir çoklu medya koleksiyonu veya çalma listesi oluşturur.',
    'Jumps straight to the Music Hub.': 'Doğrudan Müzik Merkezine gider.',
    'Automatically removes completed torrents (keeping files) so nothing seeds.': 'Tamamlanan torrentleri (dosyaları koruyarak) otomatik kaldırır; arka planda gönderim yapılmaz.',
    'Re-queries CPU, GPU, RAM, PCIe link, drivers & startup items.': 'CPU, GPU, RAM, PCIe bağlantısı, sürücüler ve başlangıç öğelerini yeniden sorgular.',
    'Queries Windows Update for newer WHQL driver packages.': 'Daha yeni WHQL sürücü paketleri için Windows Update servisini sorgular.',
    'Checks Microsoft Update Catalog for core chipset, GPU, audio & LAN drivers.': 'Temel yonga seti, GPU, ses ve ağ sürücüleri için Microsoft Update Kataloğunu denetler.',
    'Starts downloading and installing all listed driver updates (UAC required).': 'Listelenen tüm sürücü güncellemelerini indirip kurmaya başlar (Yönetici onayı gerekir).',
    'Reads live DDC/CI settings directly from the ASUS OLED monitor.': 'ASUS OLED monitörden doğrudan canlı DDC/CI donanım ayarlarını okur.',
    'Turns Windows HDR output on or off for the active display.': 'Etkin ekran için Windows HDR çıkışını açar veya kapatır.',
    'Opens overlay & OSD controls (RTSS, Special K, ReShade, Capture).': 'Ekran üstü katman ve OSD kontrollerini (RTSS, Special K, ReShade, Kayıt) açar.',
    'Jumps to Devices & Input for USB, controller, mouse & keyboard tools.': 'USB, kontrolcü, fare ve klavye araçları için Cihazlar ve Kumanda sekmesine gider.',
    'Opens the Realtek Audio Console for jack & MultiStream settings.': 'Jak ve çoklu akış ayarları için Realtek Ses Konsolunu açar.',
    'Opens HeSuVi to pick virtual 7.1 surround HRTF profiles.': 'Sanal 7.1 çevresel HRTF profillerini seçmek için HeSuVi aracını açar.',
    'Configure multi-device mirroring groups with per-output gain & delay.': 'Çıkış bazlı kazanç ve gecikme ile çoklu cihaz ses yansıtma gruplarını yapılandırın.',
    'Shows individual volume, mute & channel format controls per audio device.': 'Her ses cihazı için ayrı ses düzeyi, susturma ve kanal biçimi kontrollerini gösterir.',
    'Opens DPI, polling rate & low-latency peripheral tuning controls.': 'DPI, yoklama hızı ve düşük gecikmeli çevre birimi ayarlarını açar.',
    'Refreshes connected PnP, USB, HID & XInput devices from Windows.': 'Windows üzerindeki bağlı PnP, USB, HID ve XInput cihazlarını yeniler.',
    'Opens Windows Device Manager to inspect drivers & hardware IDs.': 'Sürücüleri ve donanım kimliklerini incelemek için Windows Aygıt Yöneticisini açar.',
    'Opens classic Windows joy.cpl controller test & calibration panel.': 'Klasik Windows joy.cpl oyun kumandası test ve kalibrasyon panelini açar.',
    'Re-checks EXPO/XMP RAM speed, ReBAR/SAM & CPU limits after BIOS changes.': 'BIOS değişikliklerinden sonra EXPO/XMP RAM hızını, ReBAR/SAM ve CPU sınırlarını doğrular.',
    'Opens this file, folder, or linked utility.': 'Bu dosyayı, klasörü veya bağlı yardımcı aracı açar.',
    'Opens the folder containing this command-line tool in Explorer.': 'Bu komut satırı aracını içeren klasörü Gezgin içinde açar.',
    'Installs all listed missing companion apps or updates.': 'Listelenen tüm eksik yardımcı uygulamaları veya güncellemeleri kurar.',
    'Opens the matching Windows Settings page.': 'İlgili Windows Ayarları sayfasını açar.',
    'Restarts Windows Audio service to recover stuck outputs.': 'Takılan ses çıkışlarını kurtarmak için Windows Ses hizmetini yeniden başlatır.',
    'Switches this hardware or system state immediately.': 'Bu donanım veya sistem durumunu anında değiştirir.',
    'Controls network power state for the LG OLED TV.': 'LG OLED TV için ağ üzerinden güç durumunu yönetir.',
    'Applies Validated Max OC (2650/2450 MHz, 1165 mV, VRAM 2248 MHz, +20% / 347 W).': 'Doğrulanmış Maks OC profilini uygular (2650/2450 MHz, 1165 mV, VRAM 2248 MHz, +%20 / 347 W).',
    'Applies Quiet Efficiency (2500/2300 MHz, 1110 mV, power -8%, quiet fan + Zero-RPM).': 'Sessiz Verimlilik profilini uygular (2500/2300 MHz, 1110 mV, -%8 güç, sessiz fan + Zero-RPM).',
    'Shows the exact automated steps this scene runs before launching it.': 'Sahneyi başlatmadan önce çalıştıracağı tüm otomatik adımları gösterir.',
    'Opens System, Setup & Help to configure notifications, tools & guides.': 'Bildirimleri, araçları ve kılavuzları yapılandırmak için Kurulum ve Yardım bölümünü açar.',
    'Toggles the ultra-fast OLED Performance Overlay everywhere (Ctrl+Alt+O).': 'Ultra hızlı OLED Performans Göstergesini her yerde açar veya kapatır (Ctrl+Alt+O).',
    'Shows or hides the click-through everywhere OLED telemetry overlay (Ctrl+Alt+O).': 'Tıklama geçirgen OLED telemetri katmanını gösterir veya gizler (Ctrl+Alt+O).',
    'Full OLED overlay mode: hero FPS, AVG/1%/0.1%, P99/spikes, sparkline & HWiNFO64 strip.': 'Tam OLED katman modu: ana FPS, ORT/%1/%0.1, P99/takılmalar, grafik ve HWiNFO64 şeridi.',
    'Compact single-bar overlay mode: FPS, AVG/1%/0.1%, frame-time & key temps.': 'Kompakt tek çubuk modu: FPS, ORT/%1/%0.1, kare süresi ve temel sıcaklıklar.',
    'Minimal corner FPS pill mode: live FPS, 1% Low & frame time only.': 'Minimal köşe rozeti modu: yalnızca canlı FPS, %1 Düşük ve kare süresi.',
    'Imports saved CapFrameX JSON captures into the Per-Game Performance Analyzer.': 'Kaydedilmiş CapFrameX JSON kayıtlarını Oyun Bazlı Performans Analizörüne aktarır.',
    'Switches GPU immediately to Validated Max OC (347 W) for higher framerates.': 'Daha yüksek kare hızları için GPU\'yu anında Doğrulanmış Maks OC (347 W) moduna geçirir.',
    'Switches GPU to Quiet Efficiency (~260 W) to lower Hot Spot temps & fan noise.': 'Sıcaklıkları ve fan sesini düşürmek için GPU\'yu Sessiz Verimlilik (~260 W) moduna geçirir.',
    'Also writes metrics into an RTSS OSD slot for exclusive fullscreen DX11/DX12/Vulkan games.': 'Tam ekran DX11/DX12/Vulkan oyunları için ölçümleri ayrıca RTSS OSD yuvasına yazar.',
    'Scans bottleneck, thermals, background apps, WHEA, Adrenalin & PCGamingWiki to build a ranked Undoable fix plan.': 'Darboğaz, sıcaklık, arka plan uygulamaları, WHEA, Adrenalin ve PCGamingWiki verilerini tarayarak geri alınabilir onarım planı hazırlar.',
    'Applies this fix safely, saves previous state + baseline FPS when undoable, and tracks before/after proof.': 'Bu onarımı güvenle uygular, önceki durumu ve temel FPS değerini yedekler, önce/sonra farkını izler.',
    'Compares the latest recorded run against the saved baseline to score IMPROVED, NEUTRAL, or REGRESSED.': 'Son kaydı temel ölçümle karşılaştırarak İYİLEŞTİ, NÖTR veya GERİLEDİ olarak puanlar.',
    'Sends a polite window-close request (never force-kills) to free RAM and reduce background jitter.': 'RAM boşaltmak ve arka plan takılmalarını azaltmak için nazik kapatma isteği gönderir (zorla sonlandırmaz).',
    'Opens HWiNFO64 so you can enable Sensors-only Shared Memory for live CPU/GPU/rail temps & limits.': 'Canlı CPU/GPU sıcaklıkları ve güç sınırları için Paylaşılan Bellek sensörlerini açmak üzere HWiNFO64\'ü başlatır.',
    'Shows quiet real-time overlay warnings if WHEA > 0, Hot Spot >= 98°C, CPU >= 90°C, or stutter storm hits.': 'WHEA > 0, GPU Hot Spot >= 98°C, CPU >= 90°C veya yoğun takılma algılandığında gerçek zamanlı uyarı gösterir.',
    'Plays an optional soft system beep alongside live HUD warnings (30s cooldown).': 'Canlı HUD uyarılarıyla birlikte isteğe bağlı hafif bir uyarı sesi çalar (30 sn bekleme süreli).',
    'Spawns llama.cpp Vulkan (Qwen3-8B) temporarily on :18080 when no game is running, summarizes fixes, then frees 100% VRAM.': 'Oyun açık değilken geçici olarak llama.cpp Vulkan başlatır, çözümleri özetler ve ardından %100 VRAM boşaltır.',
    'Sends your message to the local llama.cpp Vulkan AI model (auto-starts on :18080 when idle).': 'Mesajınızı yerel llama.cpp Vulkan YZ modeline gönderir (boştayken otomatik başlatır).',
    'Executes this safe whitelisted app action right now.': 'Bu güvenli onaylı uygulama işlemini hemen çalıştırır.',
    'Stops llama-server on :18080 immediately to free 100% of RX 6950 XT VRAM.': 'VRAM\'in %100\'ünü anında boşaltmak için yerel llama-server hizmetini durdurur.',
    'Compares top Dec 2026 local GGUF upgrades (Gemma 4 26B A4B, Qwen3.8-27B, Qwen3-14B, Qwen4-35B) with HuggingFace links.': 'En iyi yerel GGUF modellerini (Gemma 4 26B, Qwen3.8-27B, Qwen3-14B, Qwen4-35B) HuggingFace bağlantılarıyla karşılaştırır.',
    'Opens the official HuggingFace GGUF repository in your browser.': 'Resmi HuggingFace GGUF deposunu tarayıcınızda açar.',
    'Shows all 22 MCP-compatible whitelisted tools (11 read-only + 11 permission-gated).': '22 MCP uyumlu güvenli aracın tümünü (11 salt okunur + 11 onay gerektiren) gösterir.',
    'Opens System → Companion Setup Hub to install llama.cpp Vulkan in 1 click.': 'llama.cpp Vulkan motorunu tek tıkla kurmak için Yardımcı Araç Kurulum Merkezini açar.',
    'Selects this downloaded model as your active AI Assistant brain.': 'İndirilen bu modeli etkin Yapay Zeka Asistanı modeli olarak seçer.',
    'Downloads this GGUF model with auto-resume straight into your local models folder.': 'Bu GGUF modelini kaldığı yerden devam etme desteğiyle yerel model klasörünüze indirir.',
    'Resumes the paused GGUF model download right where it stopped.': 'Duraklatılan GGUF model indirmesini kaldığı yerden sürdürür.',
    'Pauses the active download without losing progress on disk.': 'Diskteki ilerlemeyi kaybetmeden etkin indirmeyi duraklatır.',
    'Opens Visual Scene Studio to customize title, 11-Hue color, icon, visibility, and automated display/audio/GPU steps.': 'Başlık, renk teması, simge, görünürlük ve otomatik ekran/ses/GPU adımlarını düzenlemek için Görsel Sahne Stüdyosunu açar.',
    'Opens Customization Studio: household profile, TopBar/Home buttons, links, indexers, reversible tweaks, 14 services & clean Friend ZIP.': 'Özelleştirme Stüdyosunu açar: ev profili, üst çubuk düğmeleri, bağlantılar, dizinleyiciler, geri alınabilir ince ayarlar ve temiz Arkadaş ZIP paketi.',
    'Runs the read-only Check (-WhatIf) script to preview current state without modifying your system.': 'Sisteminizi değiştirmeden mevcut durumu önizlemek için salt okunur Kontrol (-WhatIf) betiğini çalıştırır.',
    'Executes the paired rollback script to restore the original system setting cleanly.': 'Orijinal sistem ayarını temiz biçimde geri yüklemek için eşleşen geri alma betiğini çalıştırır.',
    'Packages a verified self-contained portable .ZIP with zero personal history, paths, cookies, or API keys.': 'Kişisel geçmiş, yerel yollar, çerezler veya API anahtarları olmadan doğrulanmış taşınabilir .ZIP paketi oluşturur.',
    'Shares or imports sanitized scenes, custom optimizations, dossier links, indexers & party invite (zero private paths or keys).': 'Özel yol veya anahtar içermeyen temizlenmiş sahneleri, optimizasyonları, bağlantıları ve parti davetini paylaşır veya içe aktarır.',
    'Configures local llama.cpp vs OpenAI API backend, discrete GPU device, models drive, n_ctx, temperature & system persona.': 'Yerel llama.cpp veya OpenAI API motorunu, GPU seçimini, model sürücüsünü, bağlam boyutunu ve asistan kişiliğini yapılandırır.',
    'Shows the 7-tier VRAM-matched local GGUF catalog (1.7B iGPU mode up to 32B) with 1-click download, switch, and delete.': 'VRAM uyumlu 7 kademeli yerel GGUF kataloğunu (1.7B iGPU modundan 32B\'ye) tek tıkla indirme, geçiş ve silme ile gösterir.',
    'Scans installed DRM-Free, GOG, Epic & Steam games for upstream patches, free official DLCs, and anti-cheat health.': 'Kurulu DRM-Free, GOG, Epic ve Steam oyunlarını yeni yamalar, ücretsiz resmi DLC\'ler ve anti-cheat sağlığı için tarar.',
    'Opens the 6-domain 10-Foot Couch Console (Continue, Games, Movies, TV Series, Scenes, Watch & Play Together) with gamepad navigation.': 'Kumanda destekli 6 bölümlü TV Koltuk Konsolunu (Devam Et, Oyunlar, Filmler, Diziler, Sahneler, Birlikte İzle/Oyna) açar.',
    'Switches Streamlined vs Cockpit mode, Breeze/Linear/OLED/Light themes, TopBar pills, Sidebar order & custom CSS.': 'Sade veya Tam Kokpit modunu, Breeze/Linear/OLED/Açık temaları, üst çubuk düğmelerini, kenar çubuğu sırasını ve özel CSS\'i değiştirir.',
    'Synchronizes Movie/TV mpv playback (<40ms) or connects LAN Relay / Co-Op library matching with friends.': 'Arkadaşlarla <40 ms senkronlu Film/Dizi mpv oynatımını veya LAN Relay / Co-Op kütüphane eşleşmesini başlatır.',
    'Active and receiving real-time data right now.': 'Şu anda etkin ve gerçek zamanlı veri alıyor.',
    'Installed and ready to launch.': 'Kurulu ve başlatmaya hazır.',
    'Not detected on this PC yet — install or locate it to enable.': 'Bu bilgisayarda henüz algılanmadı — etkinleştirmek için kurun veya konumunu gösterin.',
    'One-time configuration required before live tracking works.': 'Canlı takibin çalışması için tek seferlik yapılandırma gerekiyor.',
    'Downloaded or added within the last 7 days.': 'Son 7 gün içinde indirildi veya eklendi.',
    'Within normal recommended operating range.': 'Önerilen normal çalışma aralığında.',
    'Worth reviewing — slightly outside recommended target.': 'İncelenmeye değer — önerilen hedefin biraz dışında.',
    'Average FPS dropped compared with the selected baseline capture.': 'Ortalama FPS, seçili temel ölçüme kıyasla düştü.',
    'Average FPS improved compared with the selected baseline capture.': 'Ortalama FPS, seçili temel ölçüme kıyasla arttı.',
    'Lossless uncompressed or bit-exact compressed audio.': 'Kayıpsız sıkıştırılmamış veya bit-birebir sıkıştırılmış ses.',
    'Lossy compressed audio (smaller disk footprint).': 'Kayıplı sıkıştırılmış ses (daha az disk alanı kaplar).',
    'High Dynamic Range video metadata detected.': 'Yüksek Dinamik Aralık (HDR) video meta verisi algılandı.',
    'Ultra HD 3840×2160 resolution.': 'Ultra HD 3840×2160 çözünürlük.',
    'Managed by the local Steam client.': 'Yerel Steam istemcisi tarafından yönetiliyor.',
    'Music library track, album, or download job.': 'Müzik kütüphanesi parçası, albümü veya indirme görevi.',
    'Movie file, stream, or catalog entry.': 'Film dosyası, akışı veya katalog kaydı.',
    'TV series episode, season, or tracked show.': 'Dizi bölümü, sezonu veya takip edilen dizi.',
    'PC game entry or launcher item.': 'PC oyunu kaydı veya başlatıcı öğesi.',
    'Direct HTTP/HTTPS download job managed by Ultimate Control Center.': 'Ultimate Control Center tarafından yönetilen doğrudan HTTP/HTTPS indirme görevi.',
    'Waiting in queue or paused — safe to resume anytime.': 'Kuyrukta bekliyor veya duraklatıldı — istediğiniz zaman güvenle sürdürebilirsiniz.',
    'Actively transferring right now.': 'Şu anda etkin olarak indiriliyor.',
    'Finished downloading and saved to disk.': 'İndirme tamamlandı ve diske kaydedildi.',
    'Stopped due to an error — hover row or click Retry to inspect.': 'Bir hata nedeniyle durdu — incelemek için satırın üzerine gelin veya Yeniden Dene\'ye tıklayın.',
    'Missing or partial leftover file detected inside the album folder.': 'Albüm klasöründe eksik veya yarım kalmış dosya algılandı.',
    'Pending Steam game update with remaining bytes to download.': 'İndirilecek verisi bulunan bekleyen Steam oyun güncellemesi.',
    'Validated RX 6950 XT Max OC active (+20% power, 2650/2450 MHz, 1165 mV).': 'Doğrulanmış RX 6950 XT Maks OC etkin (+%20 güç, 2650/2450 MHz, 1165 mV).',
    'Calibrated HDR peak luminance target for this display.': 'Bu ekran için kalibre edilmiş HDR tepe parlaklık hedefi.',
    'Local ASP.NET + WebView2 native engine running cleanly.': 'Yerel ASP.NET + WebView2 yerleşik motoru sorunsuz çalışıyor.',
    'Local AI server stopped — 100% of 16 GB VRAM free for gaming.': 'Yerel YZ sunucusu durduruldu — oyunlar için VRAM\'in %100\'ü tamamen boş.',
    'Consistency score 80–100: tight frame pacing, low stutters & healthy thermals.': 'Akıcılık puanı 80–100: dengeli kare süresi, düşük takılma ve sağlıklı sıcaklıklar.',
    'Consistency score 60–79: occasional 1% Low dips or elevated temps — worth tuning.': 'Akıcılık puanı 60–79: ara sıra %1 Düşük FPS düşüşleri veya yüksek sıcaklık — ince ayara değer.',
    'Consistency score <60: heavy frame drops, frequent stutters, hot peaks, or WHEA faults.': 'Akıcılık puanı <60: belirgin kare düşüşleri, sık takılmalar, yüksek sıcaklık veya WHEA hatası.',
    'Fix applied — play another session (or import a new CapFrameX run) to automatically verify before/after gains.': 'Onarım uygulandı — önce/sonra kazancını doğrulamak için bir oturum daha oynayın veya yeni CapFrameX kaydı içe aktarın.',
    'Latest run outperformed the saved baseline after applying this fix.': 'Bu onarım uygulandıktan sonraki son ölçüm, kayıtlı temel değerin üzerine çıktı.',
    'Previous setting was safely restored.': 'Önceki ayar güvenli biçimde geri yüklendi.',
    'Online anti-cheat detected — DLL injectors (DXVK / OptiScaler / Special K) are blocked.': 'Çevrimiçi anti-cheat algılandı — DLL enjektörleri (DXVK / OptiScaler / Special K) güvenlik için engellendi.',
    'Detected primary hardware or engine bottleneck from telemetry.': 'Telemetri verilerinden birincil donanım veya oyun motoru darboğazı algılandı.',
    'Unified live queue for Music, HTTP, qBittorrent, Steam updates & recent media.': 'Müzik, HTTP, qBittorrent, Steam güncellemeleri ve son medyalar için birleşik canlı kuyruk.',
    'Newest items detected across Movies, TV Series, Games & Music libraries.': 'Filmler, Diziler, Oyunlar ve Müzik kütüphanelerinde algılanan en yeni içerikler.',
    'Real pending Steam updates (shared-depot HL2 & 0-byte flags filtered out).': 'Gerçek bekleyen Steam güncellemeleri (ortak depo ve 0 bayt işaretleri filtrelendi).',
    'Persistent job history stored locally (download-history.json).': 'Yerel olarak saklanan kalıcı indirme geçmişi (download-history.json).',
    'Fast click-through OLED overlay (Ctrl+Alt+O), RTSS exclusive fullscreen mirror & per-game 1%/0.1% Low stutter analyzer.': 'Hızlı tıklama geçirgen OLED katmanı (Ctrl+Alt+O), RTSS tam ekran yansıtma ve oyun bazlı %1/%0.1 Düşük takılma analizörü.',
    'Reads Documents\\CapFrameX\\Captures\\*.json to compare AVG, 1% & 0.1% lows.': 'ORT, %1 ve %0.1 düşük FPS değerlerini karşılaştırmak için CapFrameX yakalama dosyalarını okur.',
    'One-click launcher & installer for GPU/CPU tuning, monitoring & stability tools.': 'GPU/CPU ince ayar, izleme ve kararlılık araçları için tek tıkla başlatıcı ve kurucu.',
    'Checks AMD driver registry settings against OLED/VRR low-latency recommendations.': 'AMD sürücü kayıt defteri ayarlarını OLED/VRR düşük gecikme önerileriyle karşılaştırır.',
    'Scans Windows Update & device health for newer or problematic drivers.': 'Daha yeni veya sorunlu sürücüler için Windows Update ve aygıt sağlığını tarar.',
    'Verifies EXPO/XMP RAM speed, ReBAR/SAM, and safe CPU/GPU tuning status.': 'EXPO/XMP RAM hızını, ReBAR/SAM desteğini ve güvenli CPU/GPU ayar durumunu doğrular.',
    'Default folders for Music, Films, TV, Games & Direct Downloads in pc-profile.json.': 'Müzik, Film, Dizi, Oyun ve Doğrudan İndirmeler için varsayılan klasörler.',
    'Installs and launches helper apps like FFmpeg, mpv, qBittorrent & utilities.': 'FFmpeg, mpv, qBittorrent ve diğer yardımcı araçları kurar ve başlatır.',
    'Configures API keys and enriches posters, ratings, codecs & BPM/key/mood tags.': 'API anahtarlarını yapılandırır; posterleri, puanları, kodekleri ve BPM/ton/ruh hali etiketlerini zenginleştirir.',
    'View, add, edit, or test system-wide keyboard shortcuts and conflicts.': 'Sistem genelindeki klavye kısayollarını ve çakışmaları görüntüleyin, ekleyin, düzenleyin veya test edin.',
    'Switches solo headsets, desk speakers, or multi-device mirrored outputs.': 'Tekil kulaklık, masa hoparlörü veya çoklu cihaz yansıtmalı ses çıkışları arasında geçiş yapar.',
    'Equalizer APO parametric curves and virtual 7.1 surround processing.': 'Equalizer APO parametrik eğrileri ve sanal 7.1 çevresel ses işleme.',
    'Display mode switching, calibrated HDR nits & burn-in protection tools.': 'Ekran modu değiştirme, kalibre edilmiş HDR nit değerleri ve OLED yanma koruma araçları.',
    'Split-screen, dual-headset & shared couch presets for two players.': 'İki oyuncu için bölünmüş ekran, çift kulaklık ve ortak koltuk ön ayarları.',
    'Learns from your finished items, scores & notes to refine recommendations.': 'Tamamladığınız içeriklerden, puanlarınızdan ve notlarınızdan öğrenerek önerileri geliştirir.',
    'Click to change.': 'Değiştirmek için tıklayın.',
    'Click to run or toggle.': 'Çalıştırmak veya değiştirmek için tıklayın.',
    'Click to run, open, or toggle this control.': 'Bu kontrolü çalıştırmak, açmak veya değiştirmek için tıklayın.',
    'Currently ON — click to turn OFF.': 'Şu anda AÇIK — KAPATMAK için tıklayın.',
    'Currently OFF — click to turn ON.': 'Şu anda KAPALI — AÇMAK için tıklayın.',
    'Click to toggle.': 'Değiştirmek için tıklayın.',
    'Drag to adjust value.': 'Değeri ayarlamak için sürükleyin.',
    'Click to toggle this option.': 'Bu seçeneği değiştirmek için tıklayın.',

    // Right-Click Context Menu Labels & Subtitles
    'Added Game': 'Eklenen Oyun',
    'Added Film': 'Eklenen Film',
    'Film': 'Film',
    'Auto-Tune & Play Now': 'Otomatik Ayarla ve Oynat',
    'Download via Hydra (24 Sources)': 'Hydra ile İndir (24 Kaynak)',
    'Download via Hydra (No Launcher)': 'Hydra ile İndir (Başlatıcısız)',
    'Play Together With Friends': 'Arkadaşlarla Birlikte Oyna',
    'Watch Together With Friends': 'Arkadaşlarla Birlikte İzle',
    'Open 4-Tab Game Dossier & Mods': '4 Sekmeli Oyun Stüdyosu ve Modları Aç',
    'Custom Hardware Auto-Tune Recipe': 'Özel Donanım Otomatik Ayar Tarifi',
    'Custom Auto-Tune Recipe': 'Özel Otomatik Ayar Tarifi',
    'Remove ★ Favorite': '★ Favorilerden Çıkar',
    'Mark ★ Favorite': '★ Favorilere Ekle',
    'Unhide Game': 'Oyunu Görünür Yap',
    'Hide Game': 'Oyunu Gizle',
    'Find & Download in Discover': 'Keşfet\'te Bul ve İndir',
    'Remove from Saved Library': 'Kaydedilen Kütüphaneden Kaldır',
    'Remove from Saved Film Library': 'Kaydedilen Film Kütüphanesinden Kaldır',
    'Save to Film Library (Watchlist)': 'Film Kütüphanesine Kaydet (İzleme Listesi)',
    'Remove from Saved Games Library': 'Kaydedilen Oyun Kütüphanesinden Kaldır',
    'Add to Games Library (No Download Yet)': 'Oyun Kütüphanesine Ekle (Henüz İndirmeden)',
    'Remove from Saved Music Library': 'Kaydedilen Müzik Kütüphanesinden Kaldır',
    'Save Album to Music Library': 'Albümü Müzik Kütüphanesine Kaydet',
    'Stream Wirelessly to Smart TV': 'Akıllı TV\'ye Kablosuz Aktar',
    'Cast, Notes, Scores & Subtitles': 'Oyuncular, Notlar, Puanlar ve Altyazılar',
    'Remove from Watchlist': 'İzleme Listesinden Çıkar',
    'Add to ♥ Watchlist': '♥ İzleme Listesine Ekle',
    'Mark Unwatched': 'İzlenmedi Olarak İşaretle',
    'Mark ✓ Watched': '✓ İzlendi Olarak İşaretle',
    'Move to Recycle Bin…': 'Geri Dönüşüm Kutusuna Taşı…',
    'Episodes, Cast & Season Pack Downloads': 'Bölümler, Oyuncular ve Sezon Paketi İndirmeleri',
    'Choose Quality & Download Sources': 'Kalite ve İndirme Kaynaklarını Seç',
    'Stream 4K HDR Trailer in MPC-HC64': '4K HDR Fragmanı MPC-HC64 ile İzle',
    'Collections & Custom Labels': 'Koleksiyonlar ve Özel Etiketler',
    'Open Official IMDb Page': 'Resmi IMDb Sayfasını Aç',
    'Browse Seasons & Download Packs': 'Sezonlara Göz At ve Paket İndir',
    '+ Track in TV Series Library': '+ Dizi Kütüphanesinde Takip Et',
    'Inspect 24 Hydra Sources & PC Specs': '24 Hydra Kaynağını ve PC Gereksinimlerini İncele',
    'Check PC, 4K HDR & FPS Readiness (AI)': 'PC, 4K HDR ve FPS Uyumunu Denetle (YZ)',
    'Open Steam Store Page': 'Steam Mağaza Sayfasını Aç',
    'Stream Tracks & 30s Previews': 'Parçaları ve 30 sn Önizlemeleri Dinle',
    'Add to Playlist / Custom Labels': 'Çalma Listesine / Özel Etiketlere Ekle',

    // Confirmation Dialogs & Toast Notifications
    'Action Applied': 'İşlem Uygulandı',
    'Action Error': 'İşlem Hatası',
    'Please Confirm Action': 'Lütfen İşlemi Onaylayın',
    'Execute Tool': 'Aracı Çalıştır',
    'Download & Upgrade In-Place': 'İndir ve Yerinde Yükselt',
    'Apply Selected Fixes': 'Seçili Onarımları Uygula',
    'Revert All Changes': 'Tüm Değişiklikleri Geri Al',
    'Revert All Ledger Changes': 'Tüm Kayıt Defteri Değişikliklerini Geri Al',
    'Apply Stutter Radar Fixes': 'Takılma Radarı Onarımlarını Uygula',
    'Confirm Deep Storage Cleanup': 'Derin Depolama Temizliğini Onayla',
    'Confirm Shielded Full-Build Upgrades': 'Korumalı Tam Sürüm Yükseltmelerini Onayla',
    'Cancel Active Downloads': 'Etkin İndirmeleri İptal Et',
    'Recycle Selected Items': 'Seçili Öğeleri Geri Dönüşüme Gönder',
    'An automatic safety checkpoint of your current settings will be saved first.': 'Önce mevcut ayarlarınızın otomatik bir güvenlik yedeği kaydedilecektir.',
    'An automatic Checkpoint will be saved first.': 'Önce otomatik bir Kontrol Noktası yedeği kaydedilecektir.',
    'All other settings stay untouched, and an automatic Checkpoint will be saved first.': 'Diğer tüm ayarlar korunur ve önce otomatik bir Kontrol Noktası yedeği kaydedilir.',
    'A timestamped Checkpoint + .bak backup will be created automatically first.': 'Önce zaman damgalı bir Kontrol Noktası + .bak yedeği otomatik olarak oluşturulacaktır.',
    'You can re-enrich fresh ratings & advisories anytime.': 'İstediğiniz zaman güncel puanları ve içerik rehberini yeniden çekebilirsiniz.',
    'You can restore it in 1 click anytime.': 'İstediğiniz zaman tek tıkla geri yükleyebilirsiniz.',
    'You will need to re-download this multi-GB file to use it again.': 'Tekrar kullanmak için bu çok GB boyutundaki dosyayı yeniden indirmeniz gerekecektir.',
    'Reset Hybrid AI Router & AMD Lemonade configuration back to defaults?': 'Hibrit YZ Yönlendirici ve AMD Lemonade yapılandırması varsayılanlara sıfırlansın mı?',
    'Remove this custom cloud AI provider?': 'Bu özel bulut YZ sağlayıcısı kaldırılsın mı?',
    'Restore ALL pre-sync .ucc_sync_bak backup files locally?': 'Eşitleme öncesi tüm .ucc_sync_bak yedek dosyaları yerel olarak geri yüklensin mi?',
    'Reset ALL 5 download locations back to standard user profile defaults?': '5 indirme konumunun tümü standart kullanıcı profili varsayılanlarına sıfırlansın mı?',
    'Remove this household profile?': 'Bu ev profili kaldırılsın mı?',
    'Clear local offline telemetry trace log?': 'Yerel çevrimdışı telemetri izleme günlüğü temizlensin mi?',
    'Roll back Ultimate Control Center to the previous saved build? All profiles, rules, and saves stay untouched.': 'Ultimate Control Center önceki kayıtlı sürüme geri alınsın mı? Tüm profiller, kurallar ve oyun kayıtları korunur.',
    'Delete ALL verified .ucc-update-shield backup folders to reclaim disk space?': 'Disk alanı kazanmak için doğrulanmış tüm .ucc-update-shield yedek klasörleri silinsin mi?',
    'Permanently delete this game save backup snapshot from disk?': 'Bu oyun kaydı yedek görüntüsü diskten kalıcı olarak silinsin mi?',
    'Permanently delete this gameplay recording / replay clip from disk?': 'Bu oyun kaydı / tekrar klibi diskten kalıcı olarak silinsin mi?',
    'Reset Themes, Custom CSS, Sidebar tab ordering & TopBar buttons to clean Cockpit defaults?': 'Temalar, Özel CSS, Kenar Çubuğu sıralaması ve Üst Çubuk düğmeleri temiz Kokpit varsayılanlarına sıfırlansın mı?',
    'Reset ONLY Pop-Up Notification Policy & all 10 event categories back to Rich Pop-Up defaults?': 'YALNIZCA Açılır Bildirim Politikası ve 10 etkinlik kategorisi Zengin Bildirim varsayılanlarına sıfırlansın mı?',
    'Restore ALL backed-up RenoDX .addon64.bak / .addon32.bak files across every game?': 'Tüm oyunlardaki yedeklenmiş RenoDX .addon64.bak / .addon32.bak dosyaları geri yüklensin mi?',
    'Restore ALL backed-up RenoDX .addon64.bak / .addon32.bak files?': 'Yedeklenmiş tüm RenoDX .addon64.bak / .addon32.bak dosyaları geri yüklensin mi?',
    'Restore ALL original GOG Galaxy64.dll / Galaxy.dll backups (.ucc_orig) across every GOG game?': 'Tüm GOG oyunlarındaki orijinal GOG Galaxy64.dll / Galaxy.dll yedekleri (.ucc_orig) geri yüklensin mi?',
    'Reset ALL scenes back to factory defaults?': 'TÜM sahneler fabrika varsayılanlarına sıfırlansın mı?',
    'Reset Wave 5 Cloud Perks & Fallback toggles to factory defaults? (Issued friend tokens stay preserved.)': 'Bulut Avantajları ve Yedek anahtarları fabrika varsayılanlarına sıfırlansın mı? (Oluşturulan arkadaş anahtarları korunur.)',
    'Reset Open Media provider toggles and default quality tiers to factory defaults?': 'Açık Medya sağlayıcı anahtarları ve varsayılan kalite seviyeleri fabrika varsayılanlarına sıfırlansın mı?',
    'Added to Library.': 'Kütüphaneye eklendi.',
    'Could not add to Library.': 'Kütüphaneye eklenemedi.',
    'Removed from Library.': 'Kütüphaneden kaldırıldı.',
    'Could not remove.': 'Kaldırılamadı.',
    'Cancelled all active downloads.': 'Tüm etkin indirmeler iptal edildi.',
    'No local media file path to stream.': 'Aktarılacak yerel medya dosya yolu bulunamadı.',
    'Smart TV wireless stream connection is already in progress…': 'Akıllı TV kablosuz yayın bağlantısı zaten devam ediyor…',
    'Wireless stream ready.': 'Kablosuz yayın hazır.',
    'Waking Archive HDD for deep film index...': 'Derin film dizini için Arşiv HDD uyandırılıyor…',
    'Triggered game installer.': 'Oyun kurucusu başlatıldı.',
    'Could not undo change.': 'Değişiklik geri alınamadı.',
    'Undo request failed.': 'Geri alma isteği başarısız oldu.',
    'Live Events & Auto-Updates Armed': 'Canlı Etkinlikler ve Otomatik Güncellemeler Hazır',
    'All Scenes': 'Tüm Sahneler',
    'Hybrid AI Router': 'Hibrit YZ Yönlendirici',
    'Cloud AI Provider': 'Bulut YZ Sağlayıcısı',
    'Auto-Tune Overrides': 'Otomatik Ayar Profilleri',
    'Pre-Sync Backups': 'Eşitleme Öncesi Yedekler',
    'Checkpoint': 'Kontrol Noktası',
    'Download Locations': 'İndirme Konumları',
    'Household Profile': 'Ev Profili',
    'Custom Sound': 'Özel Ses',
    'Telemetry Trace Log': 'Telemetri İzleme Günlüğü',
    'App Build': 'Uygulama Sürümü',
    'Roll Back App Build': 'Uygulama Sürümünü Geri Al',
    'Shield Backup Folders': 'Koruma Yedek Klasörleri',
    'Save Backup Snapshot': 'Kayıt Yedeği Görüntüsü',
    'Metadata Cache': 'Meta Veri Önbelleği',
    'Quarantined Hook DLLs': 'Karantinadaki Kanca DLL Dosyaları',
    'Gameplay Recording': 'Oyun Kaydı',
    'Collection Items': 'Koleksiyon Öğeleri',
    'Appearance & Layout': 'Görünüm ve Düzen',
    'Pop-Up Policy': 'Bildirim Politikası',
    'RenoDX Backups': 'RenoDX Yedekleri',
    'Original GOG Galaxy DLLs': 'Orijinal GOG Galaxy DLL Dosyaları',
    'Wave 5 Defaults': 'Bulut Avantajları Varsayılanları',
    'Open Media Defaults': 'Açık Medya Varsayılanları',
    'Game Save Snapshot': 'Oyun Kaydı Yedeği',
    'Prompt Preset': 'Komut Şablonu',
    'Local AI Model': 'Yerel YZ Modeli',
    'invite link': 'Davet bağlantısı',
    'link': 'Bağlantı',
    'message': 'Mesaj'
  },
  de: {
    // Hover Tooltip Titles & Tags
    'Info': 'Info',
    'Home': 'Start',
    'AI': 'KI',
    'Together': 'Zusammen',
    'Stats': 'Statistik',
    'Cinema': 'Kino',
    'TV': 'Serien / TV',
    'Lists': 'Listen',
    'Queue': 'Warteschlange',
    'Perf / Bench': 'Leistung',
    'Drivers': 'Treiber',
    'Display': 'Bildschirm',
    'Audio': 'Audio',
    'Input': 'Eingabe',
    'Storage': 'Speicher',
    'Setup': 'Setup',
    'Customize': 'Anpassen',
    'Doctor': 'Diagnose',
    'Help / F1': 'Hilfe / F1',
    'Stop': 'Stopp',
    'Retry': 'Wiederholen',
    'Undo': 'Rückgängig',
    'Confirm': 'Bestätigen',
    'Paths': 'Pfade',
    'Sync': 'Sync',
    'Jump': 'Öffnen',
    'Move': 'Verschieben',
    'Tune': 'Optimieren',
    'Safe Scan': 'Schonender Scan',
    'Meta': 'Metadaten',
    'Smart': 'Smart',
    'Filter': 'Filter',
    'Done': 'Fertig',
    'Taste': 'Geschmack',
    'Hide': 'Ausblenden',
    'Update': 'Update',
    'Launch': 'Starten',
    'Web': 'Web',
    'On': 'An',
    'Off': 'Aus',
    'ON': 'AN',
    'OFF': 'AUS',
    'Check': 'Prüfen',
    'Format': 'Format',
    'Capture': 'Aufnahme',
    'Mode': 'Modus',
    'Tab': 'Reiter',
    'Diary': 'Tagebuch',
    'Add': 'Hinzufügen',
    'Create': 'Erstellen',
    'Scan': 'Scan',
    'Catalog': 'Katalog',
    'HUD': 'HUD',
    'Surround': 'Surround',
    'Router': 'Router',
    'Mixer': 'Mixer',
    'System': 'System',
    'Power': 'Strom',
    'Steps': 'Schritte',
    'Overlay': 'Overlay',
    'Auto-Fix': 'Auto-Reparatur',
    'Verify': 'Prüfen',
    'Safe': 'Sicher',
    'Sensors': 'Sensoren',
    'Alert': 'Warnung',
    'Local AI': 'Lokale KI',
    'Chat': 'Chat',
    'Run': 'Ausführen',
    'Models': 'Modelle',
    'Model': 'Modell',
    'Scenes': 'Szenen',
    'Studio': 'Studio',
    'Safe Preview': 'Sichere Vorschau',
    'Release': 'Paket',
    'Share': 'Teilen',
    'AI Engine': 'KI-Engine',
    'Updates': 'Updates',
    'Couch UI': 'Couch-Modus',
    'Layout': 'Layout',
    'Status': 'Status',
    'Missing': 'Fehlt',
    'Recent': 'Neu',
    'OK': 'OK',
    'Caution': 'Hinweis',
    'Bench': 'Benchmark',
    'Video': 'Video',
    'Source': 'Quelle',
    'Domain': 'Bereich',
    'Error': 'Fehler',
    'Warning': 'Warnung',
    'Engine': 'Engine',
    'Tier': 'Stufe',
    'Win': 'Verbessert',
    'Safety': 'Sicherheit',
    'Cause': 'Ursache',
    'Window': 'Fenster',
    'Nav': 'Navigation',
    'Order': 'Reihenfolge',
    'Option': 'Option',
    'Action': 'Aktion',
    'Metric': 'Messwert',
    'Slider': 'Regler',
    'Toggle': 'Schalter',
    'Selection': 'Auswahl',
    'Toggle Setting': 'Einstellung umschalten',
    'Games Hub': 'Spiele-Zentrale',
    'Movies Library': 'Filmbibliothek',
    'TV Series Tracker': 'Serien-Tracker',
    'Music Hub': 'Musik-Zentrale',
    'Downloads & Open Media': 'Downloads & Freie Medien',
    'Setup, Connections & Portability': 'Setup, Verbindungen & Portabilität',
    'Diagnostics, Doctor & Rollback': 'Diagnose, Doktor & Rollback',
    'Help, Tools & Interactive Manual (F1)': 'Hilfe, Werkzeuge & Interaktives Handbuch (F1)',
    'Help & Interactive Manual (F1)': 'Hilfe & Interaktives Handbuch (F1)',
    'Minimize to Tray': 'In System-Tray minimieren',
    'Maximize / Restore': 'Maximieren / Wiederherstellen',
    'Back': 'Zurück',
    'Forward': 'Vorwärts',
    'Move Up': 'Nach oben',
    'Move Down': 'Nach unten',
    'Configure & Dossier': 'Konfigurieren & Dossier',
    'Tune & Customize': 'Optimieren & Anpassen',
    'Favorite': 'Favorit',
    'Collections & Labels': 'Sammlungen & Etiketten',
    'Watch & Play Together': 'Zusammen schauen & spielen',
    'Test Audio Chime': 'Testton abspielen',
    'Details & Info': 'Details & Info',

    // Hover Tooltip Descriptions (hoverInfoCatalog.js)
    '1-click room, gaming, cinema & date-night presets with live rig status.': '1-Klick-Szenen für Raum, Gaming, Kino & Date-Night inklusive Live-Systemstatus.',
    'Resume games, films, TV & music from this month plus smart recommendations.': 'Spiele, Filme, Serien & Musik aus diesem Monat fortsetzen plus smarte Empfehlungen.',
    'Local llama.cpp Vulkan chatbot with live token streaming, UI jump pills & safe confirmed actions.': 'Lokaler llama.cpp-Vulkan-Assistent mit Live-Streaming, Direkt-Navigation & sicher bestätigten Aktionen.',
    'Play Games Together (LAN Relay, Parity, Moonlight) & Watch Movies/TV Together (<40ms sync or P2P stream).': 'Zusammen spielen (LAN-Relay, Parity, Moonlight) & Filme/Serien synchron (<40 ms oder P2P-Stream) schauen.',
    'Playtime, watch diary, taste profile & disk space analytics across all libraries.': 'Spielzeit, Filmtagebuch, Geschmacksprofil & Speicherplatz-Analysen über alle Bibliotheken.',
    'Launch, optimize, mod & track Steam, Hydra & local PC games with auto-recipes.': 'Steam-, Hydra- & lokale PC-Spiele mit automatischen Hardware-Profilen starten, optimieren & modden.',
    '4K/HDR/DoVi movie player, shaders, subtitles, Downloads scan & Taste matching.': '4K/HDR/DoVi-Filmplayer, Shader, Untertitel-/Synchro-Studio, Download-Scan & Geschmacksabgleich.',
    'Episode progress, auto-detected Downloads folders, watched ticks & launch recipes.': 'Episodenfortschritt, automatisch erkannte Download-Ordner, Gesehen-Status & Abspielprofile.',
    'Unified albums, songs, OSTs, downloads, BPM/key/mood tags & optional Qobuz.': 'Vereinte Alben, Titel, Soundtracks, Downloads, BPM-/Tonart-/Stimmungs-Tags & optionales Qobuz.',
    'Custom cross-media lists, playlists & curated watch/play queues.': 'Eigene medienübergreifende Listen, Playlists & kuratierte Wiedergabelisten.',
    'Steam-style queue for Music, HTTP, qBittorrent, Game Updates & Open Archive Cinema / Lossless FLAC Radio.': 'Übersichtliche Warteschlange für Musik, HTTP, qBittorrent, Spiel-Updates, Open-Archive-Kino & FLAC-Radio.',
    'Before/After PresentMon 2.6 A/B Game Benchmarks, 15s Whole-PC Micro-Bench, GPU OC, Auto-Optimizer, Batch High-FPS, HWiNFO & 60 FPS OSD.': 'Vorher/Nachher-PresentMon-2.6-Benchmarks, 15s-PC-Kurztest, GPU-OC, Auto-Optimierer, HWiNFO & 60-FPS-OSD.',
    'Official Windows Update WHQL drivers, Microsoft Update Catalog .cab installer, Vendor Updaters, Device Manager diagnostics & WinGet upgrades.': 'Offizielle Windows-Update-WHQL-Treiber, Microsoft-Update-Katalog-.cab-Installer, Hersteller-Tools & WinGet-Updates.',
    'Desk OLED 4K 240 / 1080p 480 switch, LG TV HGiG, HDR nits & OLED protection.': 'Desk-OLED-Wechsel (4K 240 / 1080p 480), LG-TV-HGiG, HDR-Spitzenhelligkeit & OLED-Schutz.',
    'Stereo / 5.1 / 7.1 formats, HeSuVi virtual surround, dual-headset router & mic EQ.': 'Stereo-/5.1-/7.1-Formate, HeSuVi-Virtual-Surround, Dual-Headset-Router & Mikrofon-EQ.',
    'Controllers, batteries, mice, keyboards, polling rates & connected USB hardware.': 'Controller, Akkustände, Mäuse, Tastaturen, Abtastraten & verbundene USB-Hardware.',
    'Cross-drive game mover, Steam depot analyzer, duplicate media & safe orphan cache cleanup.': 'Laufwerksübergreifender Spiele-Umzug, Steam-Depot-Analyse, Duplikatfinder & sichere Cache-Bereinigung.',
    '60s Setup Wizard, Companion Dependency Matrix, Vault Paths, Unified API Keys & Cloud Perks, Checkpoints, Diff Importer & Clean Friend .ZIP Builder.': '60s-Einrichtungsassistent, Begleit-Tools, Bibliothekspfade, API-Schlüssel, Checkpoints & sauberer Freundes-.ZIP-Builder.',
    'Themes, Custom CSS, Cockpit/Streamlined Mode, EN/TR/DE Language, Sidebar/TopBar Layout, Profiles, Sound Themes, Global Hotkeys, Gamepad Chords, Remote & IF->THEN Rules.': 'Designs, eigenes CSS, Cockpit-/Kompakt-Modus, EN/TR/DE-Sprache, Layout, Profile, Sound-Themen, Hotkeys & Automationen.',
    '1-Click Master Heal & Verify, 6-Pillar Crash Doctor, 10-Probe BIST, Path & Shortcut Healer, Live RAM/Watcher Profiler, Undo Ledger, Pop-Up Policy & Self-Updater.': '1-Klick-Komplettreparatur, Crash-Doktor, 10-Stufen-Selbsttest, Pfad-Reparatur, Rollback-Verlauf & Pop-Up-Richtlinien.',
    '60s Setup Wizard, Companions, Connections, Portability & Friend Sharing.': '60s-Einrichtungsassistent, Begleit-Tools, Verbindungen, Portabilität & Teilen mit Freunden.',
    '59-Tool Directory, Technical Pros/Cons Encyclopedia, 22 live chapters, Universal Rig Matrix, 12 playbooks, key/pad simulator & 20 diagnostic probes.': '59-Werkzeuge-Verzeichnis, Pro/Contra-Enzyklopädie, 22 Live-Kapitel, Hardware-Matrix & 20 Live-Diagnosetests.',
    'Starts playback using the optimal display, audio & EQ recipe for this item.': 'Startet die Wiedergabe mit dem optimalen Bildschirm-, Audio- & EQ-Profil für dieses Element.',
    'Opens video playback with matched HDR/shader/subtitle & audio settings.': 'Startet die Videowiedergabe mit abgestimmten HDR-, Shader-, Untertitel- & Audio-Einstellungen.',
    'Continues paused download(s) or playback right where it left off.': 'Setzt pausierte Downloads oder die Wiedergabe genau an der letzten Stelle fort.',
    'Pauses active download(s) or playback without losing progress.': 'Pausiert aktive Downloads oder die Wiedergabe ohne Fortschrittsverlust.',
    'Stops the active task cleanly right away.': 'Beendet die aktive Aufgabe sofort und sauber.',
    'Cancels the current action or closes this dialog without saving.': 'Bricht die aktuelle Aktion ab oder schließt diesen Dialog ohne Speichern.',
    'Re-queues failed or incomplete files for another attempt.': 'Reiht fehlgeschlagene oder unvollständige Dateien für einen neuen Versuch ein.',
    'Removes this entry (files go to Recycle Bin when deleting local media).': 'Entfernt diesen Eintrag (lokale Mediendateien werden sicher in den Papierkorb verschoben).',
    'Clears finished/log entries from the list without deleting downloaded files.': 'Entfernt abgeschlossene oder Protokoll-Einträge aus der Liste, ohne Dateien zu löschen.',
    'Re-scans live state and updates counts, statuses, and disk files.': 'Scannt den Live-Status neu und aktualisiert Zähler, Statuswerte und lokale Dateien.',
    'Re-scans live sensors, statuses, and library data.': 'Scannt Live-Sensoren, Statuswerte und Bibliotheksdaten neu.',
    'Saves these changes persistently to your local config file.': 'Speichert diese Änderungen dauerhaft in Ihrer lokalen Konfigurationsdatei.',
    'Applies the selected configuration right away.': 'Wendet die gewählte Konfiguration sofort an.',
    'Reverts back to the previous snapshot or safe default state.': 'Stellt den vorherigen Schnappschuss oder sicheren Standardzustand wieder her.',
    'Closes this panel or modal.': 'Schließt dieses Bedienfeld oder Fenster.',
    'Closes or dismisses this panel, modal, or entry.': 'Schließt oder verwirft dieses Fenster, Bedienfeld oder diesen Eintrag.',
    'Confirms and closes this dialog.': 'Bestätigt und schließt diesen Dialog.',
    'Copies this text, log, or command straight to your clipboard.': 'Kopiert diesen Text, dieses Protokoll oder diesen Befehl direkt in die Zwischenablage.',
    'Copies text or diagnostics straight to your clipboard.': 'Kopiert Text oder Diagnosedaten direkt in die Zwischenablage.',
    'Hides window quietly to the Windows System Tray (Ctrl+Shift+Space).': 'Minimiert das Fenster lautlos in den Windows-System-Tray (Ctrl+Shift+Space).',
    'Toggles window between maximized fullscreen and desktop window.': 'Wechselt zwischen maximiertem Vollbild und normalem Desktop-Fenster.',
    'Returns to the previous page in navigation history (Alt+Left).': 'Kehrt zur vorherigen Seite im Navigationsverlauf zurück (Alt+Links).',
    'Moves forward in navigation history (Alt+Right).': 'Geht im Navigationsverlauf eine Seite vorwärts (Alt+Rechts).',
    'Moves this item one position higher in order.': 'Verschiebt dieses Element in der Reihenfolge um eine Position nach oben.',
    'Moves this item one position lower in order.': 'Verschiebt dieses Element in der Reihenfolge um eine Position nach unten.',
    'Removes this item safely.': 'Entfernt dieses Element sicher.',
    'Opens this directory directly in Windows Explorer.': 'Öffnet diesen Ordner direkt im Windows Explorer.',
    'Opens full per-item optimization, mod, audio & metadata settings.': 'Öffnet detaillierte Optimierungs-, Mod-, Audio- & Metadaten-Einstellungen für dieses Element.',
    'Opens hardware, audio, or layout tuning controls.': 'Öffnet Feinabstimmungen für Hardware, Audio oder Oberfläche.',
    'Toggles Favorite status for quick filtering and taste ranking.': 'Schaltet den Favoriten-Status für Schnellfilter und Empfehlungen um.',
    'Adds or edits custom collections and cross-media tags.': 'Fügt eigene Sammlungen und medienübergreifende Etiketten hinzu oder bearbeitet sie.',
    'Opens Friends & Party sync for this title.': 'Öffnet die Freunde- & Party-Synchronisation für diesen Titel.',
    'Plays a short stereo verification chime on this output.': 'Spielt einen kurzen Stereo-Testklang auf diesem Audioausgang ab.',
    'Opens detailed dossier and technical inspection.': 'Öffnet das vollständige Dossier und die technische Detailansicht.',
    'Opens Steam directly on its Downloads manager page.': 'Öffnet Steam direkt auf der Download-Verwaltungsseite.',
    'Opens Steam Downloads so you can trigger this pending game update.': 'Öffnet die Steam-Downloads, um dieses ausstehende Spiel-Update zu starten.',
    'Opens this item’s detail page or info modal.': 'Öffnet die Detailseite oder das Infofenster dieses Elements.',
    'Triggers Steam integrity verification for this game’s local files.': 'Startet die Steam-Dateiprüfung für die lokalen Dateien dieses Spiels.',
    'Opens Download Locations to set default drives/folders per media type.': 'Öffnet die Download-Speicherorte, um Standardordner pro Medientyp festzulegen.',
    'Opens the native Windows folder picker to choose a destination path.': 'Öffnet die Windows-Ordnerauswahl zum Wählen eines Zielpfads.',
    'Adds the pasted direct http:// or https:// URL into the download queue.': 'Fügt die eingefügte direkte http://- oder https://-URL zur Download-Warteschlange hinzu.',
    'Saves v5.3 [WebUI] + No-Seed config and restarts qBittorrent on 127.0.0.1:8080.': 'Speichert die WebUI- & Zero-Seed-Konfiguration und startet qBittorrent auf 127.0.0.1:8080 neu.',
    'Configures qBittorrent localhost WebUI (port 8080) and No-Seed Auto-Remove.': 'Konfiguriert das lokale qBittorrent-WebUI (Port 8080) und automatisches Entfernen ohne Seeding.',
    'Writes the selected folder as qBittorrent’s Default Save Path.': 'Setzt den gewählten Ordner als Standard-Speicherpfad in qBittorrent.',
    'Jumps straight to this item’s library section.': 'Springt direkt zum Bibliotheksbereich dieses Elements.',
    'Opens this file or folder directly in Windows Explorer.': 'Öffnet diese Datei oder diesen Ordner direkt im Windows Explorer.',
    'Moves this completed download cleanly into your main library folder.': 'Verschiebt diesen abgeschlossenen Download sauber in Ihren Hauptbibliotheksordner.',
    'Opens per-item display, Hz, GPU, audio format & EQ optimization settings.': 'Öffnet elementbezogene Bildschirm-, Hz-, GPU-, Audioformat- & EQ-Optimierungen.',
    'Single-threaded, cooled-down audio scan for BPM, key, energy & mood tags.': 'Ressourcenschonender Einzelthread-Audioscan für BPM-, Tonart-, Energie- & Stimmungs-Tags.',
    'Fetches missing metadata, ratings, genres, posters, or audio specs.': 'Ruft fehlende Metadaten, Bewertungen, Genres, Poster oder Audiospezifikationen ab.',
    'Builds a matching queue using this track’s BPM, key, energy & mood.': 'Erstellt eine passende Wiedergabeliste anhand von BPM, Tonart, Energie & Stimmung.',
    'Opens extensive faceted filters (ratings, genres, codecs, moods, nudity, etc.).': 'Öffnet umfangreiche Detailfilter (Bewertungen, Genres, Codecs, Stimmung, Altersfreigabe usw.).',
    'Marks this item as finished so tracking & taste recommendations update.': 'Markiert diesen Titel als abgeschlossen, damit Fortschritt & Empfehlungen aktualisiert werden.',
    'Saves positive feedback to personalize future recommendations.': 'Speichert positives Feedback für präzisere persönliche Empfehlungen.',
    'Records negative feedback or hides this item without deleting files.': 'Speichert negatives Feedback oder blendet das Element aus, ohne Dateien zu löschen.',
    'Shows items from every source/category without filtering.': 'Zeigt Elemente aus allen Quellen und Kategorien ungefiltert an.',
    'Filters or switches to the Music category.': 'Filtert oder wechselt zur Kategorie Musik.',
    'Filters or switches to the Movies category.': 'Filtert oder wechselt zur Kategorie Filme.',
    'Filters or switches to the TV Series category.': 'Filtert oder wechselt zur Kategorie Serien.',
    'Filters or switches to the Games category.': 'Filtert oder wechselt zur Kategorie Spiele.',
    'Downloads and installs every missing utility listed here via WinGet.': 'Lädt alle hier aufgeführten fehlenden Hilfsprogramme über WinGet herunter und installiert sie.',
    'Installs this tool or update (Windows may ask for UAC confirmation).': 'Installiert dieses Werkzeug oder Update (Windows fragt ggf. nach Administratorrechten).',
    'Updates this package or driver to the latest available version.': 'Aktualisiert dieses Paket oder diesen Treiber auf die neueste verfügbare Version.',
    'Launches this utility directly from its installed path.': 'Startet dieses Hilfsprogramm direkt aus seinem Installationspfad.',
    'Opens the vendor’s official page in your browser.': 'Öffnet die offizielle Herstellerseite in Ihrem Browser.',
    'Turns this feature or startup item on.': 'Aktiviert diese Funktion oder diesen Autostart-Eintrag.',
    'Turns this feature or startup item off.': 'Deaktiviert diese Funktion oder diesen Autostart-Eintrag.',
    'Checks live sources for newer drivers or app versions.': 'Prüft Online-Quellen auf neuere Treiber- oder Programmversionen.',
    'Routes audio exclusively to this single output device.': 'Leitet die Audioausgabe exklusiv an dieses einzelne Ausgabegerät.',
    'Mirrors audio simultaneously to multiple outputs with independent delay/gain.': 'Spiegelt Audio gleichzeitig auf mehrere Ausgänge mit eigener Verzögerung und Lautstärke.',
    'Mutes or unmutes this audio output or microphone channel.': 'Schaltet diesen Audioausgang oder Mikrofonkanal stumm bzw. wieder aktiv.',
    'Switches device mix format to 2.0 Stereo (ideal for music & HeSuVi).': 'Stellt das Mix-Format auf 2.0 Stereo um (ideal für Musik & HeSuVi).',
    'Requests 5.1 surround mix format if supported by the driver.': 'Fordert das 5.1-Surround-Format an, sofern vom Treiber unterstützt.',
    'Requests 7.1 surround mix format (falls back cleanly to 5.1 / 2.0 if rejected).': 'Fordert 7.1-Surround an (fällt sauber auf 5.1 / 2.0 zurück, falls nicht unterstützt).',
    'Targets the desk OLED monitor (4K 240 Hz / 1080p 480 Hz dual-mode).': 'Wählt den Schreibtisch-OLED-Monitor (4K 240 Hz / 1080p 480 Hz Dual-Mode).',
    'Switches desk OLED to ultra-low-latency 1080p 480 Hz mode.': 'Schaltet den Schreibtisch-OLED in den extrem latenzarmen 1080p-480-Hz-Modus.',
    'Controls HDR peak luminance, tone-mapping, or OLED-safe subtitle calibration.': 'Steuert HDR-Spitzenhelligkeit, Tone-Mapping oder OLED-schonende Untertitelkalibrierung.',
    'Applies Quiet Efficiency GPU profile (~260 W, quieter fan curve, Zero-RPM).': 'Aktiviert das leise Effizienz-GPU-Profil (~260 W, ruhige Lüfterkurve, Zero-RPM).',
    'Applies Validated Max OC GPU profile (2650/2450 MHz, 1165 mV, +20% / 347 W).': 'Aktiviert das geprüfte Max-OC-GPU-Profil (2650/2450 MHz, 1165 mV, +20 % / 347 W).',
    'Resets GPU clocks, voltage & power limit back to AMD factory defaults.': 'Setzt GPU-Taktraten, Spannung & Power-Limit auf AMD-Werkseinstellungen zurück.',
    'Launches the optional Qobuz desktop app.': 'Startet die optionale Qobuz-Desktop-App.',
    'Opens live HWiNFO64 sensors, GPU OC profiles, CapFrameX & drivers.': 'Öffnet Live-HWiNFO64-Sensoren, GPU-OC-Profile, CapFrameX & Treiberverwaltung.',
    'Opens the Omnibox (Ctrl+K) to jump anywhere or run any command by text.': 'Öffnet die Universalsuche (Ctrl+K), um direkt zu navigieren oder Befehle auszuführen.',
    'Captures a tone-mapped 4K HDR→SDR screenshot of the active display.': 'Erstellt einen farbkorrigierten 4K-HDR→SDR-Screenshot des aktiven Bildschirms.',
    'Toggles or restores Windows Game Mode & low-latency background preset.': 'Schaltet den Windows-Spielmodus und das Niedriglatenz-Profil um.',
    'Shows entertainment started, played, watched, or listened to this month.': 'Zeigt in diesem Monat begonnene, gespielte, gesehene oder gehörte Medien.',
    'Shows entertainment activity from the rolling last 30 days.': 'Zeigt Ihre Medien- und Spielaktivitäten der letzten 30 Tage.',
    'Shows every unfinished game, film, TV show & music item to resume.': 'Zeigt alle angefangenen Spiele, Filme, Serien & Musiktitel zum Fortsetzen.',
    'Filters this list down to just that media type.': 'Filtert diese Liste genau auf diesen Medientyp.',
    'Shows taste profile affinities, recommendations & disk space breakdown.': 'Zeigt Geschmacksprofil-Vorlieben, Empfehlungen & Speicherplatzverteilung.',
    'ML taste scores, playtime trends & genre affinities for your PC games.': 'Geschmackswerte, Spielzeittrends & Genre-Vorlieben für Ihre PC-Spiele.',
    'ML taste scores, watch stats & genre/director affinities for films.': 'Geschmackswerte, Sehstatistiken & Genre-/Regie-Vorlieben für Filme.',
    'Searches online catalogs to discover and add new titles.': 'Durchsucht Online-Kataloge, um neue Titel zu entdecken und vorzumerken.',
    'Searches catalogs with full IMDb/Steam-style filters & opens download options.': 'Durchsucht Kataloge mit IMDb-/Steam-Filtern und öffnet Download-Quellen.',
    'Switches to your local & added library view.': 'Wechselt zur lokalen & vorgemerkten Bibliotheksansicht.',
    'Opens your watched history, notes, scores & ML taste affinities.': 'Öffnet Ihr Filmtagebuch mit Notizen, Bewertungen & Geschmacksanalyse.',
    'Picks a fun matching title randomly using your filters & taste data.': 'Wählt anhand Ihrer Filter & Vorlieben zufällig einen passenden Titel aus.',
    'Configures dual-player split-screen layout with OLED & audio routing.': 'Konfiguriert 2-Spieler-Splitscreen inklusive OLED- & Audio-Routing.',
    'Re-detects connected Xbox/PlayStation controllers & battery levels.': 'Erkennt verbundene Xbox-/PlayStation-Controller & Akkustände neu.',
    'Launches Nucleus Co-Op for multi-instance local split-screen gaming.': 'Startet Nucleus Co-Op für lokales Split-Screen-Gaming.',
    'Jumps to TV Series Discover to track a new show.': 'Öffnet Serien-Entdecken, um eine neue Serie zu verfolgen.',
    'Opens your unified offline, OST & downloaded music library.': 'Öffnet Ihre vereinte Offline-, Soundtrack- & Download-Musikbibliothek.',
    'Searches tracks/albums online and downloads directly in chosen quality.': 'Sucht Titel/Alben online und lädt sie direkt in Wunschqualität herunter.',
    'Imports music playlists/URLs from web apps, files, or streaming links.': 'Importiert Musik-Playlists oder Links aus Web-Apps, Dateien oder Streaming-URLs.',
    'Creates a custom cross-media collection or playlist.': 'Erstellt eine eigene medienübergreifende Sammlung oder Playlist.',
    'Jumps straight to the Music Hub.': 'Wechselt direkt zur Musik-Zentrale.',
    'Automatically removes completed torrents (keeping files) so nothing seeds.': 'Entfernt fertige Torrents automatisch aus der Liste (Dateien bleiben erhalten, kein Seeding).',
    'Re-queries CPU, GPU, RAM, PCIe link, drivers & startup items.': 'Fragt CPU, GPU, RAM, PCIe-Anbindung, Treiber & Autostart-Einträge neu ab.',
    'Queries Windows Update for newer WHQL driver packages.': 'Sucht über Windows Update nach neueren WHQL-Treiberpaketen.',
    'Checks Microsoft Update Catalog for core chipset, GPU, audio & LAN drivers.': 'Prüft den Microsoft Update-Katalog auf Chipsatz-, GPU-, Audio- & LAN-Treiber.',
    'Starts downloading and installing all listed driver updates (UAC required).': 'Lädt alle gelisteten Treiber-Updates herunter und installiert sie (UAC erforderlich).',
    'Reads live DDC/CI settings directly from the ASUS OLED monitor.': 'Liest Live-DDC/CI-Werte direkt vom ASUS-OLED-Monitor aus.',
    'Turns Windows HDR output on or off for the active display.': 'Schaltet die Windows-HDR-Ausgabe für den aktiven Bildschirm ein oder aus.',
    'Opens overlay & OSD controls (RTSS, Special K, ReShade, Capture).': 'Öffnet Overlay- & OSD-Steuerungen (RTSS, Special K, ReShade, Aufnahme).',
    'Jumps to Devices & Input for USB, controller, mouse & keyboard tools.': 'Öffnet Geräte & Eingabe für USB-, Controller-, Maus- & Tastatur-Werkzeuge.',
    'Opens the Realtek Audio Console for jack & MultiStream settings.': 'Öffnet die Realtek Audio Console für Anschluss- & MultiStream-Optionen.',
    'Opens HeSuVi to pick virtual 7.1 surround HRTF profiles.': 'Öffnet HeSuVi zur Auswahl virtueller 7.1-Surround-HRTF-Profile.',
    'Configure multi-device mirroring groups with per-output gain & delay.': 'Konfiguriert Multi-Ausgabe-Spiegelgruppen mit Pegel & Verzögerung je Gerät.',
    'Shows individual volume, mute & channel format controls per audio device.': 'Zeigt Lautstärke, Stummschaltung & Kanalformat einzeln pro Audiogerät.',
    'Opens DPI, polling rate & low-latency peripheral tuning controls.': 'Öffnet DPI-, Abtastraten- & Niedriglatenz-Einstellungen für Eingabegeräte.',
    'Refreshes connected PnP, USB, HID & XInput devices from Windows.': 'Aktualisiert verbundene PnP-, USB-, HID- & XInput-Geräte aus Windows.',
    'Opens Windows Device Manager to inspect drivers & hardware IDs.': 'Öffnet den Windows-Geräte-Manager zur Prüfung von Treibern & Hardware-IDs.',
    'Opens classic Windows joy.cpl controller test & calibration panel.': 'Öffnet die klassische Windows-Controller-Kalibrierung (joy.cpl).',
    'Re-checks EXPO/XMP RAM speed, ReBAR/SAM & CPU limits after BIOS changes.': 'Prüft EXPO/XMP-RAM-Takt, ReBAR/SAM & CPU-Limits nach BIOS-Änderungen.',
    'Opens this file, folder, or linked utility.': 'Öffnet diese Datei, diesen Ordner oder das verknüpfte Werkzeug.',
    'Opens the folder containing this command-line tool in Explorer.': 'Öffnet den Ordner dieses Kommandozeilen-Tools im Windows Explorer.',
    'Installs all listed missing companion apps or updates.': 'Installiert alle aufgeführten fehlenden Begleit-Apps oder Updates.',
    'Opens the matching Windows Settings page.': 'Öffnet die passende Windows-Einstellungsseite.',
    'Restarts Windows Audio service to recover stuck outputs.': 'Startet den Windows-Audiodienst neu, um blockierte Ausgänge wiederherzustellen.',
    'Switches this hardware or system state immediately.': 'Schaltet diesen Hardware- oder Systemzustand sofort um.',
    'Controls network power state for the LG OLED TV.': 'Steuert den Netzwerk-Stromzustand des LG-OLED-TVs.',
    'Applies Validated Max OC (2650/2450 MHz, 1165 mV, VRAM 2248 MHz, +20% / 347 W).': 'Aktiviert geprüftes Max-OC (2650/2450 MHz, 1165 mV, VRAM 2248 MHz, +20 % / 347 W).',
    'Applies Quiet Efficiency (2500/2300 MHz, 1110 mV, power -8%, quiet fan + Zero-RPM).': 'Aktiviert Leise-Effizienz (2500/2300 MHz, 1110 mV, -8 % Leistung, leiser Lüfter + Zero-RPM).',
    'Shows the exact automated steps this scene runs before launching it.': 'Zeigt alle automatischen Schritte dieser Szene vor der Ausführung an.',
    'Opens System, Setup & Help to configure notifications, tools & guides.': 'Öffnet Setup & Hilfe zur Konfiguration von Benachrichtigungen, Tools & Anleitungen.',
    'Toggles the ultra-fast OLED Performance Overlay everywhere (Ctrl+Alt+O).': 'Schaltet das schnelle OLED-Leistungs-Overlay überall ein oder aus (Ctrl+Alt+O).',
    'Shows or hides the click-through everywhere OLED telemetry overlay (Ctrl+Alt+O).': 'Zeigt oder verbirgt das durchklickbare OLED-Telemetrie-Overlay (Ctrl+Alt+O).',
    'Full OLED overlay mode: hero FPS, AVG/1%/0.1%, P99/spikes, sparkline & HWiNFO64 strip.': 'Vollständiges OLED-Overlay: FPS, AVG/1%/0.1%, P99/Spitzen, Verlaufskurve & HWiNFO64-Leiste.',
    'Compact single-bar overlay mode: FPS, AVG/1%/0.1%, frame-time & key temps.': 'Kompakte Einzelzeile: FPS, AVG/1%/0.1%, Frametime & Kerntemperaturen.',
    'Minimal corner FPS pill mode: live FPS, 1% Low & frame time only.': 'Minimale Eckanzeige: nur Live-FPS, 1% Low & Frametime.',
    'Imports saved CapFrameX JSON captures into the Per-Game Performance Analyzer.': 'Importiert gespeicherte CapFrameX-JSON-Messungen in die Spiel-Leistungsanalyse.',
    'Switches GPU immediately to Validated Max OC (347 W) for higher framerates.': 'Schaltet die GPU für maximale FPS sofort auf geprüftes Max-OC (347 W).',
    'Switches GPU to Quiet Efficiency (~260 W) to lower Hot Spot temps & fan noise.': 'Schaltet die GPU auf Leise-Effizienz (~260 W) für kühlere Temperaturen & leisen Betrieb.',
    'Also writes metrics into an RTSS OSD slot for exclusive fullscreen DX11/DX12/Vulkan games.': 'Schreibt Messwerte zusätzlich in einen RTSS-OSD-Slot für exklusive Vollbildspiele.',
    'Scans bottleneck, thermals, background apps, WHEA, Adrenalin & PCGamingWiki to build a ranked Undoable fix plan.': 'Analysiert Engpässe, Temperaturen, Hintergrundprozesse, WHEA, Adrenalin & PCGamingWiki für einen umkehrbaren Reparaturplan.',
    'Applies this fix safely, saves previous state + baseline FPS when undoable, and tracks before/after proof.': 'Wendet diese Optimierung sicher an, sichert Vorher-Status + Basis-FPS und protokolliert den Vorher/Nachher-Beleg.',
    'Compares the latest recorded run against the saved baseline to score IMPROVED, NEUTRAL, or REGRESSED.': 'Vergleicht die neueste Messung mit der Basislinie und bewertet VERBESSERT, NEUTRAL oder SCHLECHTER.',
    'Sends a polite window-close request (never force-kills) to free RAM and reduce background jitter.': 'Sendet eine reguläre Schließanfrage (kein hartes Beenden), um RAM freizugeben und Ruckler zu senken.',
    'Opens HWiNFO64 so you can enable Sensors-only Shared Memory for live CPU/GPU/rail temps & limits.': 'Startet HWiNFO64 zum Aktivieren des Shared-Memory-Sensorstreams für Live-Temperaturen & Limits.',
    'Shows quiet real-time overlay warnings if WHEA > 0, Hot Spot >= 98°C, CPU >= 90°C, or stutter storm hits.': 'Zeigt dezente Echtzeit-Warnungen bei WHEA > 0, Hot Spot >= 98 °C, CPU >= 90 °C oder starken Rucklern.',
    'Plays an optional soft system beep alongside live HUD warnings (30s cooldown).': 'Spielt optional einen dezenten Signalton bei Live-HUD-Warnungen ab (30 s Abklingzeit).',
    'Spawns llama.cpp Vulkan (Qwen3-8B) temporarily on :18080 when no game is running, summarizes fixes, then frees 100% VRAM.': 'Startet llama.cpp Vulkan temporär wenn kein Spiel läuft, fasst Lösungen zusammen und gibt danach 100 % VRAM frei.',
    'Sends your message to the local llama.cpp Vulkan AI model (auto-starts on :18080 when idle).': 'Sendet Ihre Nachricht an das lokale llama.cpp-Vulkan-KI-Modell (startet bei Bedarf automatisch).',
    'Executes this safe whitelisted app action right now.': 'Führt diese geprüfte, sichere App-Aktion sofort aus.',
    'Stops llama-server on :18080 immediately to free 100% of RX 6950 XT VRAM.': 'Beendet den lokalen llama-server sofort, um 100 % des GPU-VRAMs freizugeben.',
    'Compares top Dec 2026 local GGUF upgrades (Gemma 4 26B A4B, Qwen3.8-27B, Qwen3-14B, Qwen4-35B) with HuggingFace links.': 'Vergleicht empfohlene lokale GGUF-Modelle (Gemma 4 26B, Qwen3.8-27B, Qwen3-14B, Qwen4-35B) inklusive HuggingFace-Links.',
    'Opens the official HuggingFace GGUF repository in your browser.': 'Öffnet das offizielle HuggingFace-GGUF-Repository im Browser.',
    'Shows all 22 MCP-compatible whitelisted tools (11 read-only + 11 permission-gated).': 'Zeigt alle 22 MCP-kompatiblen Werkzeuge (11 schreibgeschützt + 11 mit Rückfrage).',
    'Opens System → Companion Setup Hub to install llama.cpp Vulkan in 1 click.': 'Öffnet die Begleit-Tool-Einrichtung, um llama.cpp Vulkan mit 1 Klick zu installieren.',
    'Selects this downloaded model as your active AI Assistant brain.': 'Wählt dieses heruntergeladene Modell als aktives KI-Assistenten-Modell aus.',
    'Downloads this GGUF model with auto-resume straight into your local models folder.': 'Lädt dieses GGUF-Modell mit Auto-Fortsetzung direkt in Ihren lokalen Modellordner.',
    'Resumes the paused GGUF model download right where it stopped.': 'Setzt den pausierten GGUF-Modell-Download genau an der letzten Position fort.',
    'Pauses the active download without losing progress on disk.': 'Pausiert den aktiven Download ohne Datenverlust auf dem Laufwerk.',
    'Opens Visual Scene Studio to customize title, 11-Hue color, icon, visibility, and automated display/audio/GPU steps.': 'Öffnet das Szenen-Studio zum Anpassen von Titel, Akzentfarbe, Icon, Sichtbarkeit und automatischen Hardware-Schritten.',
    'Opens Customization Studio: household profile, TopBar/Home buttons, links, indexers, reversible tweaks, 14 services & clean Friend ZIP.': 'Öffnet das Anpassungs-Studio: Haushaltsprofil, Schnellschaltflächen, Links, Indexer, umkehrbare Tweaks & sauberes Freundes-ZIP.',
    'Runs the read-only Check (-WhatIf) script to preview current state without modifying your system.': 'Führt die schreibgeschützte Prüfung (-WhatIf) aus, ohne Systemeinstellungen zu verändern.',
    'Executes the paired rollback script to restore the original system setting cleanly.': 'Führt das zugehörige Rollback-Skript aus, um die ursprüngliche Einstellung sauber wiederherzustellen.',
    'Packages a verified self-contained portable .ZIP with zero personal history, paths, cookies, or API keys.': 'Erstellt ein geprüftes portables .ZIP komplett ohne persönlichen Verlauf, lokale Pfade, Cookies oder API-Schlüssel.',
    'Shares or imports sanitized scenes, custom optimizations, dossier links, indexers & party invite (zero private paths or keys).': 'Teilt oder importiert bereinigte Szenen, Optimierungen, Links, Indexer & Party-Einladung (ohne private Pfade oder Schlüssel).',
    'Configures local llama.cpp vs OpenAI API backend, discrete GPU device, models drive, n_ctx, temperature & system persona.': 'Konfiguriert lokales llama.cpp- oder OpenAI-Backend, GPU-Auswahl, Modell-Laufwerk, Kontextgröße & System-Persona.',
    'Shows the 7-tier VRAM-matched local GGUF catalog (1.7B iGPU mode up to 32B) with 1-click download, switch, and delete.': 'Zeigt den 7-stufigen lokalen GGUF-Katalog (1.7B-iGPU bis 32B) mit 1-Klick-Download, Wechsel und Löschen.',
    'Scans installed DRM-Free, GOG, Epic & Steam games for upstream patches, free official DLCs, and anti-cheat health.': 'Prüft installierte DRM-Free-, GOG-, Epic- & Steam-Spiele auf neue Patches, Gratis-DLCs und Anti-Cheat-Integrität.',
    'Opens the 6-domain 10-Foot Couch Console (Continue, Games, Movies, TV Series, Scenes, Watch & Play Together) with gamepad navigation.': 'Öffnet die 6-teilige TV-Couch-Konsole (Weiter, Spiele, Filme, Serien, Szenen, Zusammen schauen/spielen) mit Gamepad-Steuerung.',
    'Switches Streamlined vs Cockpit mode, Breeze/Linear/OLED/Light themes, TopBar pills, Sidebar order & custom CSS.': 'Wechselt zwischen Kompakt- & Power-Cockpit, Designs (Breeze/Linear/OLED/Hell), Kopfleiste, Seitenleiste & eigenem CSS.',
    'Synchronizes Movie/TV mpv playback (<40ms) or connects LAN Relay / Co-Op library matching with friends.': 'Synchronisiert Film-/Serien-mpv-Wiedergabe (<40 ms) oder verbindet LAN-Relay / Co-Op-Spieleabgleich mit Freunden.',
    'Active and receiving real-time data right now.': 'Aktiv und empfängt aktuell Echtzeitdaten.',
    'Installed and ready to launch.': 'Installiert und sofort startbereit.',
    'Not detected on this PC yet — install or locate it to enable.': 'Auf diesem PC noch nicht gefunden — installieren oder Pfad auswählen.',
    'One-time configuration required before live tracking works.': 'Einmalige Einrichtung erforderlich, bevor die Live-Erfassung startet.',
    'Downloaded or added within the last 7 days.': 'Innerhalb der letzten 7 Tage heruntergeladen oder hinzugefügt.',
    'Within normal recommended operating range.': 'Im normalen, empfohlenen Betriebsbereich.',
    'Worth reviewing — slightly outside recommended target.': 'Prüfenswert — leicht außerhalb des empfohlenen Zielbereichs.',
    'Average FPS dropped compared with the selected baseline capture.': 'Durchschnittliche FPS liegen unter der gewählten Referenzmessung.',
    'Average FPS improved compared with the selected baseline capture.': 'Durchschnittliche FPS liegen über der gewählten Referenzmessung.',
    'Lossless uncompressed or bit-exact compressed audio.': 'Verlustfreies unkomprimiertes oder bitgenau komprimiertes Audio.',
    'Lossy compressed audio (smaller disk footprint).': 'Verlustbehaftet komprimiertes Audio (geringerer Speicherbedarf).',
    'High Dynamic Range video metadata detected.': 'High-Dynamic-Range-Videometadaten (HDR) erkannt.',
    'Ultra HD 3840×2160 resolution.': 'Ultra-HD-Auflösung (3840×2160).',
    'Managed by the local Steam client.': 'Verwaltet durch den lokalen Steam-Client.',
    'Music library track, album, or download job.': 'Musiktitel, Album oder Musik-Download.',
    'Movie file, stream, or catalog entry.': 'Filmdatei, Stream oder Katalogeintrag.',
    'TV series episode, season, or tracked show.': 'Serienfolge, Staffel oder verfolgte Serie.',
    'PC game entry or launcher item.': 'PC-Spieleintrag oder Launcher-Element.',
    'Direct HTTP/HTTPS download job managed by Ultimate Control Center.': 'Direkter HTTP/HTTPS-Download verwaltet vom Ultimate Control Center.',
    'Waiting in queue or paused — safe to resume anytime.': 'In Warteschlange oder pausiert — jederzeit sicher fortsetzbar.',
    'Actively transferring right now.': 'Wird gerade aktiv übertragen.',
    'Finished downloading and saved to disk.': 'Download abgeschlossen und auf dem Laufwerk gespeichert.',
    'Stopped due to an error — hover row or click Retry to inspect.': 'Wegen eines Fehlers gestoppt — Zeile prüfen oder Wiederholen klicken.',
    'Missing or partial leftover file detected inside the album folder.': 'Fehlende oder unvollständige Datei im Albumordner erkannt.',
    'Pending Steam game update with remaining bytes to download.': 'Ausstehendes Steam-Spielupdate mit verbleibendem Downloadvolumen.',
    'Validated RX 6950 XT Max OC active (+20% power, 2650/2450 MHz, 1165 mV).': 'Geprüftes RX-6950-XT-Max-OC aktiv (+20 % Power, 2650/2450 MHz, 1165 mV).',
    'Calibrated HDR peak luminance target for this display.': 'Kalibrierte HDR-Spitzenhelligkeit für diesen Bildschirm.',
    'Local ASP.NET + WebView2 native engine running cleanly.': 'Lokale native ASP.NET- + WebView2-Engine läuft fehlerfrei.',
    'Local AI server stopped — 100% of 16 GB VRAM free for gaming.': 'Lokaler KI-Server gestoppt — 100 % des GPU-VRAMs frei für Spiele.',
    'Consistency score 80–100: tight frame pacing, low stutters & healthy thermals.': 'Konsistenzwert 80–100: sauberes Frame-Pacing, kaum Ruckler & gesunde Temperaturen.',
    'Consistency score 60–79: occasional 1% Low dips or elevated temps — worth tuning.': 'Konsistenzwert 60–79: gelegentliche 1%-Low-Einbrüche oder erhöhte Temperaturen — Optimierung lohnt sich.',
    'Consistency score <60: heavy frame drops, frequent stutters, hot peaks, or WHEA faults.': 'Konsistenzwert <60: starke FPS-Einbrüche, häufige Ruckler, Hitzespitzen oder WHEA-Fehler.',
    'Fix applied — play another session (or import a new CapFrameX run) to automatically verify before/after gains.': 'Optimierung aktiv — weitere Sitzung spielen oder neue CapFrameX-Messung importieren, um den Gewinn zu prüfen.',
    'Latest run outperformed the saved baseline after applying this fix.': 'Die letzte Messung hat die gespeicherte Referenz nach dieser Optimierung übertroffen.',
    'Previous setting was safely restored.': 'Vorherige Einstellung wurde sicher wiederhergestellt.',
    'Online anti-cheat detected — DLL injectors (DXVK / OptiScaler / Special K) are blocked.': 'Online-Anti-Cheat erkannt — DLL-Injektoren (DXVK / OptiScaler / Special K) sind gesperrt.',
    'Detected primary hardware or engine bottleneck from telemetry.': 'Primärer Hardware- oder Engine-Engpass aus Telemetriedaten erkannt.',
    'Unified live queue for Music, HTTP, qBittorrent, Steam updates & recent media.': 'Vereinte Live-Warteschlange für Musik, HTTP, qBittorrent, Steam-Updates & neue Medien.',
    'Newest items detected across Movies, TV Series, Games & Music libraries.': 'Neueste erkannte Einträge aus Filme-, Serien-, Spiele- & Musikbibliotheken.',
    'Real pending Steam updates (shared-depot HL2 & 0-byte flags filtered out).': 'Echte ausstehende Steam-Updates (Shared-Depots & 0-Byte-Flags herausgefiltert).',
    'Persistent job history stored locally (download-history.json).': 'Dauerhafter lokal gespeicherter Download-Verlauf (download-history.json).',
    'Fast click-through OLED overlay (Ctrl+Alt+O), RTSS exclusive fullscreen mirror & per-game 1%/0.1% Low stutter analyzer.': 'Schnelles durchklickbares OLED-Overlay (Ctrl+Alt+O), RTSS-Vollbildspiegelung & 1%/0.1%-Low-Ruckelanalyse pro Spiel.',
    'Reads Documents\\CapFrameX\\Captures\\*.json to compare AVG, 1% & 0.1% lows.': 'Liest CapFrameX-Messdateien zum Vergleich von AVG-, 1%- & 0.1%-Low-FPS.',
    'One-click launcher & installer for GPU/CPU tuning, monitoring & stability tools.': '1-Klick-Starter & Installer für GPU-/CPU-Tuning-, Diagnose- & Stabilitätstools.',
    'Checks AMD driver registry settings against OLED/VRR low-latency recommendations.': 'Prüft AMD-Treiber-Einstellungen gegen empfohlene OLED-/VRR-Niedriglatenzwerte.',
    'Scans Windows Update & device health for newer or problematic drivers.': 'Prüft Windows Update & Gerätestatus auf neuere oder fehlerhafte Treiber.',
    'Verifies EXPO/XMP RAM speed, ReBAR/SAM, and safe CPU/GPU tuning status.': 'Überprüft EXPO/XMP-RAM-Takt, ReBAR/SAM und sichere CPU-/GPU-Optimierung.',
    'Default folders for Music, Films, TV, Games & Direct Downloads in pc-profile.json.': 'Standardordner für Musik, Filme, Serien, Spiele & Direkt-Downloads.',
    'Installs and launches helper apps like FFmpeg, mpv, qBittorrent & utilities.': 'Installiert und startet Begleitprogramme wie FFmpeg, mpv, qBittorrent & Werkzeuge.',
    'Configures API keys and enriches posters, ratings, codecs & BPM/key/mood tags.': 'Verwaltet API-Schlüssel und ergänzt Poster, Bewertungen, Codecs & BPM-/Tonart-Tags.',
    'View, add, edit, or test system-wide keyboard shortcuts and conflicts.': 'Systemweite Tastenkürzel und Konflikte anzeigen, hinzufügen, bearbeiten oder testen.',
    'Switches solo headsets, desk speakers, or multi-device mirrored outputs.': 'Wechselt zwischen Einzel-Headsets, Lautsprechern oder gespiegelten Mehrfachausgängen.',
    'Equalizer APO parametric curves and virtual 7.1 surround processing.': 'Parametrische Equalizer-APO-Kurven und virtueller 7.1-Surround-Klang.',
    'Display mode switching, calibrated HDR nits & burn-in protection tools.': 'Bildschirmmodus-Wechsel, kalibrierte HDR-Helligkeit & OLED-Einbrennschutz.',
    'Split-screen, dual-headset & shared couch presets for two players.': 'Split-Screen-, Dual-Headset- & Couch-Profile für zwei Spieler.',
    'Learns from your finished items, scores & notes to refine recommendations.': 'Lernt aus beendeten Titeln, Bewertungen & Notizen für bessere Empfehlungen.',
    'Click to change.': 'Klicken zum Ändern.',
    'Click to run or toggle.': 'Klicken zum Ausführen oder Umschalten.',
    'Click to run, open, or toggle this control.': 'Klicken, um dieses Steuerelement auszuführen, zu öffnen oder umzuschalten.',
    'Currently ON — click to turn OFF.': 'Derzeit AN — klicken zum AUSSCHALTEN.',
    'Currently OFF — click to turn ON.': 'Derzeit AUS — klicken zum EINSCHALTEN.',
    'Click to toggle.': 'Klicken zum Umschalten.',
    'Drag to adjust value.': 'Ziehen, um den Wert anzupassen.',
    'Click to toggle this option.': 'Klicken, um diese Option umzuschalten.',

    // Right-Click Context Menu Labels & Subtitles
    'Added Game': 'Vorgemerktes Spiel',
    'Added Film': 'Vorgemerkter Film',
    'Film': 'Film',
    'Auto-Tune & Play Now': 'Auto-Optimieren & Starten',
    'Download via Hydra (24 Sources)': 'Über Hydra laden (24 Quellen)',
    'Download via Hydra (No Launcher)': 'Über Hydra laden (ohne Launcher)',
    'Play Together With Friends': 'Mit Freunden zusammen spielen',
    'Watch Together With Friends': 'Mit Freunden zusammen anschauen',
    'Open 4-Tab Game Dossier & Mods': '4-Tab-Spiel-Dossier & Mods öffnen',
    'Custom Hardware Auto-Tune Recipe': 'Eigenes Hardware-Auto-Tune-Profil',
    'Custom Auto-Tune Recipe': 'Eigenes Auto-Tune-Profil',
    'Remove ★ Favorite': '★ Favorit entfernen',
    'Mark ★ Favorite': 'Als ★ Favorit markieren',
    'Unhide Game': 'Spiel wieder einblenden',
    'Hide Game': 'Spiel ausblenden',
    'Find & Download in Discover': 'In Entdecken suchen & laden',
    'Remove from Saved Library': 'Aus Merkliste entfernen',
    'Remove from Saved Film Library': 'Aus gespeicherter Filmbibliothek entfernen',
    'Save to Film Library (Watchlist)': 'In Filmbibliothek speichern (Merkliste)',
    'Remove from Saved Games Library': 'Aus gespeicherter Spielebibliothek entfernen',
    'Add to Games Library (No Download Yet)': 'Zur Spielebibliothek merken (noch kein Download)',
    'Remove from Saved Music Library': 'Aus gespeicherter Musikbibliothek entfernen',
    'Save Album to Music Library': 'Album in Musikbibliothek speichern',
    'Stream Wirelessly to Smart TV': 'Kabellos auf Smart-TV streamen',
    'Cast, Notes, Scores & Subtitles': 'Besetzung, Notizen, Wertungen & Untertitel',
    'Remove from Watchlist': 'Von Merkliste entfernen',
    'Add to ♥ Watchlist': 'Zur ♥ Merkliste hinzufügen',
    'Mark Unwatched': 'Als ungesehen markieren',
    'Mark ✓ Watched': 'Als ✓ gesehen markieren',
    'Move to Recycle Bin…': 'In den Papierkorb verschieben…',
    'Episodes, Cast & Season Pack Downloads': 'Folgen, Besetzung & Staffel-Downloads',
    'Choose Quality & Download Sources': 'Qualität & Download-Quellen wählen',
    'Stream 4K HDR Trailer in MPC-HC64': '4K-HDR-Trailer in MPC-HC64 abspielen',
    'Collections & Custom Labels': 'Sammlungen & Eigene Etiketten',
    'Open Official IMDb Page': 'Offizielle IMDb-Seite öffnen',
    'Browse Seasons & Download Packs': 'Staffeln durchsuchen & Pakete laden',
    '+ Track in TV Series Library': '+ In Serienbibliothek verfolgen',
    'Inspect 24 Hydra Sources & PC Specs': '24 Hydra-Quellen & PC-Anforderungen prüfen',
    'Check PC, 4K HDR & FPS Readiness (AI)': 'PC-, 4K-HDR- & FPS-Eignung prüfen (KI)',
    'Open Steam Store Page': 'Steam-Shopseite öffnen',
    'Stream Tracks & 30s Previews': 'Titel & 30s-Hörproben abspielen',
    'Add to Playlist / Custom Labels': 'Zur Playlist / Etiketten hinzufügen',

    // Confirmation Dialogs & Toast Notifications
    'Action Applied': 'Aktion angewendet',
    'Action Error': 'Aktionsfehler',
    'Please Confirm Action': 'Bitte Aktion bestätigen',
    'Execute Tool': 'Werkzeug ausführen',
    'Download & Upgrade In-Place': 'Herunterladen & Direkt aktualisieren',
    'Apply Selected Fixes': 'Ausgewählte Korrekturen anwenden',
    'Revert All Changes': 'Alle Änderungen zurücksetzen',
    'Revert All Ledger Changes': 'Alle Verlaufsänderungen zurücksetzen',
    'Apply Stutter Radar Fixes': 'Ruckel-Radar-Korrekturen anwenden',
    'Confirm Deep Storage Cleanup': 'Tiefenbereinigung bestätigen',
    'Confirm Shielded Full-Build Upgrades': 'Geschützte Vollversions-Upgrades bestätigen',
    'Cancel Active Downloads': 'Aktive Downloads abbrechen',
    'Recycle Selected Items': 'Ausgewählte Elemente in Papierkorb verschieben',
    'An automatic safety checkpoint of your current settings will be saved first.': 'Zuvor wird automatisch ein Sicherheits-Checkpoint Ihrer aktuellen Einstellungen gespeichert.',
    'An automatic Checkpoint will be saved first.': 'Zuvor wird automatisch ein Sicherheits-Checkpoint gespeichert.',
    'All other settings stay untouched, and an automatic Checkpoint will be saved first.': 'Alle übrigen Einstellungen bleiben unberührt und es wird vorab automatisch ein Checkpoint angelegt.',
    'A timestamped Checkpoint + .bak backup will be created automatically first.': 'Zuvor wird automatisch ein Checkpoint mit Zeitstempel sowie eine .bak-Sicherung erstellt.',
    'You can re-enrich fresh ratings & advisories anytime.': 'Bewertungen und Altershinweise können jederzeit neu abgerufen werden.',
    'You can restore it in 1 click anytime.': 'Sie können dies jederzeit mit 1 Klick wiederherstellen.',
    'You will need to re-download this multi-GB file to use it again.': 'Um das Modell erneut zu nutzen, muss diese mehrere GB große Datei neu heruntergeladen werden.',
    'Reset Hybrid AI Router & AMD Lemonade configuration back to defaults?': 'Hybrid-KI-Router & AMD-Lemonade-Konfiguration auf Standardwerte zurücksetzen?',
    'Remove this custom cloud AI provider?': 'Diesen benutzerdefinierten Cloud-KI-Anbieter entfernen?',
    'Restore ALL pre-sync .ucc_sync_bak backup files locally?': 'ALLE lokalen .ucc_sync_bak-Sicherungsdateien vor der Synchronisierung wiederherstellen?',
    'Reset ALL 5 download locations back to standard user profile defaults?': 'ALLE 5 Download-Speicherorte auf die Standardordner des Benutzerprofils zurücksetzen?',
    'Remove this household profile?': 'Dieses Haushaltsprofil entfernen?',
    'Clear local offline telemetry trace log?': 'Lokales Offline-Telemetrieprotokoll leeren?',
    'Roll back Ultimate Control Center to the previous saved build? All profiles, rules, and saves stay untouched.': 'Ultimate Control Center auf die vorherige gespeicherte Version zurücksetzen? Alle Profile, Regeln und Spielstände bleiben erhalten.',
    'Delete ALL verified .ucc-update-shield backup folders to reclaim disk space?': 'ALLE geprüften .ucc-update-shield-Sicherungsordner löschen, um Speicherplatz freizugeben?',
    'Permanently delete this game save backup snapshot from disk?': 'Diesen Spielstand-Sicherungsschnappschuss dauerhaft vom Laufwerk löschen?',
    'Permanently delete this gameplay recording / replay clip from disk?': 'Diese Spielaufnahme / diesen Replay-Clip dauerhaft vom Laufwerk löschen?',
    'Reset Themes, Custom CSS, Sidebar tab ordering & TopBar buttons to clean Cockpit defaults?': 'Designs, eigenes CSS, Seitenleisten-Reihenfolge & Kopfleisten-Schaltflächen auf Cockpit-Standard zurücksetzen?',
    'Reset ONLY Pop-Up Notification Policy & all 10 event categories back to Rich Pop-Up defaults?': 'NUR die Pop-Up-Benachrichtigungsrichtlinie & alle 10 Ereigniskategorien auf Standard zurücksetzen?',
    'Restore ALL backed-up RenoDX .addon64.bak / .addon32.bak files across every game?': 'ALLE gesicherten RenoDX-.addon64.bak-/.addon32.bak-Dateien über alle Spiele hinweg wiederherstellen?',
    'Restore ALL backed-up RenoDX .addon64.bak / .addon32.bak files?': 'ALLE gesicherten RenoDX-.addon64.bak-/.addon32.bak-Dateien wiederherstellen?',
    'Restore ALL original GOG Galaxy64.dll / Galaxy.dll backups (.ucc_orig) across every GOG game?': 'ALLE originalen GOG-Galaxy64.dll-/Galaxy.dll-Sicherungen (.ucc_orig) für alle GOG-Spiele wiederherstellen?',
    'Reset ALL scenes back to factory defaults?': 'ALLE Szenen auf Werkseinstellungen zurücksetzen?',
    'Reset Wave 5 Cloud Perks & Fallback toggles to factory defaults? (Issued friend tokens stay preserved.)': 'Cloud-Zusatzfunktionen & Fallback-Schalter auf Werkseinstellungen zurücksetzen? (Freundes-Tokens bleiben erhalten.)',
    'Reset Open Media provider toggles and default quality tiers to factory defaults?': 'Open-Media-Anbieter & Standard-Qualitätsstufen auf Werkseinstellungen zurücksetzen?',
    'Added to Library.': 'Zur Bibliothek hinzugefügt.',
    'Could not add to Library.': 'Konnte nicht zur Bibliothek hinzugefügt werden.',
    'Removed from Library.': 'Aus der Bibliothek entfernt.',
    'Could not remove.': 'Konnte nicht entfernt werden.',
    'Cancelled all active downloads.': 'Alle aktiven Downloads wurden abgebrochen.',
    'No local media file path to stream.': 'Kein lokaler Mediendateipfad zum Streamen vorhanden.',
    'Smart TV wireless stream connection is already in progress…': 'Kabellose Smart-TV-Streamingverbindung läuft bereits…',
    'Wireless stream ready.': 'Kabelloser Stream bereit.',
    'Waking Archive HDD for deep film index...': 'Archiv-HDD wird für den Tiefenscan aufgeweckt…',
    'Triggered game installer.': 'Spiel-Installer wurde gestartet.',
    'Could not undo change.': 'Änderung konnte nicht rückgängig gemacht werden.',
    'Undo request failed.': 'Rückgängig-Anfrage fehlgeschlagen.',
    'Live Events & Auto-Updates Armed': 'Live-Ereignisse & Auto-Updates aktiv',
    'All Scenes': 'Alle Szenen',
    'Hybrid AI Router': 'Hybrid-KI-Router',
    'Cloud AI Provider': 'Cloud-KI-Anbieter',
    'Auto-Tune Overrides': 'Auto-Tune-Profile',
    'Pre-Sync Backups': 'Pre-Sync-Sicherungen',
    'Checkpoint': 'Checkpoint',
    'Download Locations': 'Download-Speicherorte',
    'Household Profile': 'Haushaltsprofil',
    'Custom Sound': 'Eigene Sounddatei',
    'Telemetry Trace Log': 'Telemetrie-Protokoll',
    'App Build': 'App-Version',
    'Roll Back App Build': 'App-Version zurücksetzen',
    'Shield Backup Folders': 'Update-Shield-Sicherungen',
    'Save Backup Snapshot': 'Spielstand-Schnappschuss',
    'Metadata Cache': 'Metadaten-Cache',
    'Quarantined Hook DLLs': 'Isolierte Hook-DLLs',
    'Gameplay Recording': 'Spielaufnahme',
    'Collection Items': 'Sammlungseinträge',
    'Appearance & Layout': 'Darstellung & Layout',
    'Pop-Up Policy': 'Pop-Up-Richtlinie',
    'RenoDX Backups': 'RenoDX-Sicherungen',
    'Original GOG Galaxy DLLs': 'Originale GOG-Galaxy-DLLs',
    'Wave 5 Defaults': 'Cloud-Standardwerte',
    'Open Media Defaults': 'Open-Media-Standardwerte',
    'Game Save Snapshot': 'Spielstand-Sicherung',
    'Prompt Preset': 'Prompt-Vorlage',
    'Local AI Model': 'Lokales KI-Modell',
    'invite link': 'Einladungslink',
    'link': 'Link',
    'message': 'Nachricht'
  }
};

for (const lang of ['tr', 'de']) {
  const src = EXTRA_UX_PHRASES[lang];
  const dst = EXACT_PHRASES[lang];
  for (const [k, v] of Object.entries(src)) {
    if (dst[k] === undefined) dst[k] = v;
  }
}

const MEDIA_NOUN_TR = {
  film: 'film',
  films: 'film',
  movie: 'film',
  movies: 'film',
  game: 'oyun',
  games: 'oyun',
  track: 'parça',
  tracks: 'parça',
  song: 'şarkı',
  songs: 'şarkı',
  album: 'albüm',
  albums: 'albüm',
  episode: 'bölüm',
  episodes: 'bölüm',
  series: 'dizi',
  show: 'dizi',
  shows: 'dizi',
  item: 'öğe',
  items: 'öğe',
  tool: 'araç',
  tools: 'araç',
  model: 'model',
  models: 'model',
  chapter: 'bölüm',
  chapters: 'bölüm',
  scene: 'sahne',
  scenes: 'sahne',
  rule: 'kural',
  rules: 'kural',
  source: 'kaynak',
  sources: 'kaynak',
  file: 'dosya',
  files: 'dosya',
  driver: 'sürücü',
  drivers: 'sürücü',
  device: 'cihaz',
  devices: 'cihaz'
};

const MEDIA_NOUN_DE = {
  film: 'Film',
  films: 'Filme',
  movie: 'Film',
  movies: 'Filme',
  game: 'Spiel',
  games: 'Spiele',
  track: 'Titel',
  tracks: 'Titel',
  song: 'Song',
  songs: 'Songs',
  album: 'Album',
  albums: 'Alben',
  episode: 'Folge',
  episodes: 'Folgen',
  series: 'Serien',
  show: 'Serie',
  shows: 'Serien',
  item: 'Element',
  items: 'Elemente',
  tool: 'Werkzeug',
  tools: 'Werkzeuge',
  model: 'Modell',
  models: 'Modelle',
  chapter: 'Kapitel',
  chapters: 'Kapitel',
  scene: 'Szene',
  scenes: 'Szenen',
  rule: 'Regel',
  rules: 'Regeln',
  source: 'Quelle',
  sources: 'Quellen',
  file: 'Datei',
  files: 'Dateien',
  driver: 'Treiber',
  drivers: 'Treiber',
  device: 'Gerät',
  devices: 'Geräte'
};

function mapMediaNoun(word, lang) {
  const key = String(word || '').trim().toLowerCase();
  if (lang === 'tr') return MEDIA_NOUN_TR[key] || translateSubPhrase(word, lang);
  if (lang === 'de') return MEDIA_NOUN_DE[key] || translateSubPhrase(word, lang);
  return word;
}

function translateSubPhrase(text, lang, depth = 1) {
  const s = String(text || '').trim();
  if (!s) return s;
  return translateCorePhrase(s, lang, depth);
}

const PATTERN_RULES = {
  tr: [
    // Timestamped Activity Strip & Runtime Count Badges
    [/^\[(\d{2}:\d{2}:\d{2})\]\s+\[([^\]]+)\]\s+(.+)$/, (_, ts, scope, rest) => {
      const hasDash = /\s+--$/.test(rest);
      const clean = hasDash ? rest.replace(/\s+--$/, '') : rest;
      return `[${ts}] [${translateSubPhrase(scope, 'tr')}] ${translateSubPhrase(clean, 'tr')}${hasDash ? ' --' : ''}`;
    }],
    [/^\[(\d{2}:\d{2}:\d{2})\]\s+(.+)$/, (_, ts, rest) => `[${ts}] ${translateSubPhrase(rest, 'tr')}`],
    [/^This Month\s*\(([^)]+)\)$/i, (_, c) => `Bu Ay (${c})`],
    [/^Connected\s*\(([\d,.]+)\)$/i, (_, n) => `Bağlı (${n})`],
    [/^Disconnected\s*\(([\d,.]+)\)$/i, (_, n) => `Bağlı Değil (${n})`],
    [/^Scoped Token\s*\(([^)]+)\)$/i, (_, id) => `Kapsamlı Jeton (${id})`],
    [/^Building 1-File All-in-One Friend \.EXE for\s+(.+?)\s*\((.+)\)\.{0,3}$/i, (_, name) => `${name} için Tek Dosyalı Arkadaş .EXE paketi derleniyor (kişisel geçmiş yok, oda ve paket hazır ayarlı)…`],
    [/^Built single-file Friend installer\s+'([^']+)'\s*\(([^)]+)\)!?$/i, (_, fn, info) => `Tek dosyalı Arkadaş kurulum paketi oluşturuldu: '${fn}' (${info})!`],
    [/^Friend \.EXE build failed:\s*(.+)$/i, (_, err) => `Arkadaş .EXE derlemesi başarısız: ${err}`],
    [/^Cached\s+([\d,.]+)\s+public Steam achievements for AppID\s+(\d+)\.?$/i, (_, n, id) => `Uygulama ID ${id} için ${n} açık Steam başarımı önbelleğe alındı.`],
    [/^Tools\s*&\s*MCP\s*\(([^)]+)\)$/i, (_, c) => `Araçlar ve MCP (${c})`],
    [/^([\d,.]+)\s+OST Albums$/i, (_, n) => `${n} Oyun Müziği Albümü`],
    [/^([\d,.]+)\s+Built-In Tools(?:\s*\(Click for Guide\))?$/i, (m, n) => m.includes('(') ? `${n} Yerleşik Araç (Kılavuz için Tıklayın)` : `${n} Yerleşik Araç`],
    [/^All In-Progress\s*\(([^)]+)\)$/i, (_, c) => `Devam Edenlerin Tümü (${c})`],
    [/^No loaded films matched your active filters\s*\(([\d,.]+)\s+scanned\)\.?$/i, (_, n) => `Etkin filtrelerinizle eşleşen yüklü film bulunamadı (${n} tarandı).`],
    [/^No TV series matched your active filters\s*\(([\d,.]+)\s+scanned\)\.?$/i, (_, n) => `Etkin filtrelerinizle eşleşen dizi bulunamadı (${n} tarandı).`],
    [/^No loaded albums matched your active filters\s*\(([\d,.]+)\s+scanned\)\.?$/i, (_, n) => `Etkin filtrelerinizle eşleşen yüklü albüm bulunamadı (${n} tarandı).`],
    [/^Cover-art poster wall of all\s+([\d,.]+)\s+owned 2-player games\s*\(([\d,.]+)\s+Installed\s*\+\s*([\d,.]+)\s+Cloud Ready\)\s+with Metacritic MC, Auto-Optimal Settings\s*&\s*multi-display split setups\.$/i, (_, a, b, c) => `Metacritic puanı, otomatik en uygun ayarlar ve çoklu ekran bölünmüş kurulumlarla sahip olunan ${a} iki oyunculu oyunun poster duvarı (${b} Yüklü + ${c} Bulutta Hazır).`],
    [/^Universal Game\s*&\s*DRM-Free Update Center\s*\(([\d,.]+)\s+Installed Games\)$/i, (_, n) => `Evrensel Oyun ve DRM-Free Güncelleme Merkezi (${n} Yüklü Oyun)`],
    [/^1-Click Patch Deltas Only\s*\(([\d,.]+)\)$/i, (_, n) => `Tek Tıkla Yalnızca Delta Yamalar (${n})`],
    [/^1\.\s*Version\s*&\s*Update Scanner\s*\(([\d,.]+)\)$/i, (_, n) => `1. Sürüm ve Güncelleme Tarayıcısı (${n})`],
    [/^3\.\s*Active Update Jobs\s*\(([\d,.]+)\)$/i, (_, n) => `3. Etkin Güncelleme Görevleri (${n})`],
    [/^4\.\s*Update Ledger\s*&\s*1-Click Rollback\s*\(([\d,.]+)\)$/i, (_, n) => `4. Güncelleme Kaydı ve Tek Tıkla Geri Alma (${n})`],
    [/^Apply Drop Folder Now\s*\(([\d,.]+)\)$/i, (_, n) => `Bırakma Klasörünü Şimdi Uygula (${n})`],
    [/^All Installed\s*\(([\d,.]+)\)$/i, (_, n) => `Tüm Yüklüler (${n})`],
    [/^All Updates\s*\(([\d,.]+)\)$/i, (_, n) => `Tüm Güncellemeler (${n})`],
    [/^All Series\s*\(([\d,.]+)\)$/i, (_, n) => `Tüm Diziler (${n})`],
    [/^All\s+([\d,.]+k\+)\s+Games$/i, (_, n) => `Tüm ${n} Oyun`],
    [/^Auto Save Timeline\s*\(([\d,.]+)\)$/i, (_, n) => `Otomatik Kayıt Zaman Çizelgesi (${n})`],
    [/^Point-in-Time Save Timeline\s*\(([\d,.]+)\s+Snapshots across\s+([\d,.]+)\s+Games\)$/i, (_, a, b) => `Anlık Kayıt Zaman Çizelgesi (${b} Oyunda ${a} Anlık Görüntü)`],
    [/^([\d,.]+)\s+Local Vault\s*[•·]\s*([\d,.]+)\s+Added\s*\(Not Downloaded\)$/i, (_, a, b) => `${a} Yerel Arşiv • ${b} Eklenen (İndirilmemiş)`],
    [/^Download 4K MKV to\s+(.+)$/i, (_, p) => `4K MKV Olarak Şuraya İndir: ${p}`],
    [/^Game Updates Available\s*[—–-]\s*All Stores\s*&\s*DRM-Free\s*\(([\d,.]+)\)$/i, (_, n) => `Mevcut Oyun Güncellemeleri — Tüm Mağazalar ve DRM-Free (${n})`],
    [/^Smart Changed-Files Sync\s*\(([\d,.]+)\)$/i, (_, n) => `Akıllı Değişen Dosya Eşitleme (${n})`],
    [/^Recently Downloaded Across All Libraries\s*\(([\d,.]+)\)$/i, (_, n) => `Tüm Kütüphanelerde Son İndirilenler (${n})`],
    [/^\(?([\d,.]+)\s+non-Steam installed games tracked\s*[•·]\s*(?:Save\s*)?&\s*RenoDX HDR Mod Shield active on in-place patches\)?\.?$/i, (_, n) => `(${n} Steam dışı kurulu oyun izleniyor • yerinde yamalarda Kayıt ve RenoDX HDR Mod Kalkanı etkin).`],
    [/^All Devices Mixer\s*\(([\d,.]+)\s+Out\s*\/\s*([\d,.]+)\s+In\)$/i, (_, a, b) => `Tüm Cihazlar Mikseri (${a} Çıkış / ${b} Giriş)`],
    [/^([\d,.]+)\s+active screen\(s\)$/i, (_, n) => `${n} etkin ekran`],
    [/^Select Visible\s*\(([\d,.]+)\)$/i, (_, n) => `Görünürleri Seç (${n})`],
    [/^Bulk Devices\s*\(([^)]+)\):?$/i, (_, c) => `Toplu Cihaz İşlemleri (${translateSubPhrase(c, 'tr')}):`],
    [/^Music\s*&\s*OSTs\s*\(([\d,.]+)\)$/i, (_, n) => `Müzik ve Oyun Müzikleri (${n})`],
    [/^3-Gate Games\s*\(([\d,.]+)\)$/i, (_, n) => `3 Aşamalı Oyun Doğrulaması (${n})`],
    [/^Clean All Safe Caches\s*\(([^)]+)\)$/i, (_, sz) => `Tüm Güvenli Önbellekleri Temizle (${sz})`],
    [/^Empty All Recycle Bins\s*\(([^)]+)\)$/i, (_, sz) => `Tüm Geri Dönüşüm Kutularını Boşalt (${sz})`],
    [/^Large Leftover Archives\s*&\s*Installers Across All Drives\s*\(([^)]+)\)$/i, (_, info) => `Tüm Sürücülerdeki Büyük Artık Arşivler ve Kurulum Dosyaları (${info})`],
    [/^All\s+([\d,.]+)\s+Tools\s*&\s*Pros\/Cons$/i, (_, n) => `Tüm ${n} Araç ve Artıları/Eksileri`],
    [/^([\d,.]+)\s+Games Merged$/i, (_, n) => `${n} Oyun Birleştirildi`],
    [/^([\d,.]+)\s+Movies Indexed$/i, (_, n) => `${n} Film Dizinlendi`],
    [/^∞\s*Auto-Scroll\s*\(([\d,.]+)\/Batch\)\s+Active$/i, (_, n) => `∞ Otomatik Kaydırma (${n}/Paket) Etkin`],
    [/^Zero black boxes:\s*inspect your\s+([\d,.]+\+?)\s*hr gaming\/cinema\/music profile,\s*Couple Watched Diary,\s*configurable White-Box recommendation weights,\s*and Game\s*&\s*Film ML dashboards\.$/i, (_, h) => `Sıfır kara kutu: ${h} saatlik oyun/sinema/müzik profilinizi, Çift İzleme Günlüğünü, yapılandırılabilir öneri ağırlıklarını ve Oyun/Film analiz panellerini inceleyin.`],
    [/^(.+?)\s*\((\d+\.\d+\.\d+\.\d+)\)\s+is currently in deep standby or offline from Wi-Fi\.([\s\S]*)$/i, (_, tv, ip) => `${tv} (${ip}) şu anda derin beklemede veya Wi-Fi bağlantısı kapalı. Windows HDMI geçişi görüntü sinyalini anında keser; ancak otomatik WebOS TV kapatma ve Wi-Fi üzerinden uyandırma için TV'nin yönlendiricinize bağlı olması gerekir.`],
    [/^Scoped Token Minted\s*\(([^)]+)\)$/i, (_, id) => `Kapsamlı Jeton Üretildi (${id})`],

    // Recursive Label:Value prefixes
    [/^Sort:\s*(.+)$/i, (_, x) => `Sırala: ${translateSubPhrase(x, 'tr')}`],
    [/^Group:\s*(.+)$/i, (_, x) => `Grupla: ${translateSubPhrase(x, 'tr')}`],
    [/^Filter:\s*(.+)$/i, (_, x) => `Filtre: ${translateSubPhrase(x, 'tr')}`],
    [/^View:\s*(.+)$/i, (_, x) => `Görünüm: ${translateSubPhrase(x, 'tr')}`],
    [/^Status:\s*(.+)$/i, (_, x) => `Durum: ${translateSubPhrase(x, 'tr')}`],
    [/^Mode:\s*(.+)$/i, (_, x) => `Mod: ${translateSubPhrase(x, 'tr')}`],
    [/^Source:\s*(.+)$/i, (_, x) => `Kaynak: ${translateSubPhrase(x, 'tr')}`],
    [/^Engine:\s*(.+)$/i, (_, x) => `Motor: ${translateSubPhrase(x, 'tr')}`],
    [/^Active:\s*(.+)$/i, (_, x) => `Etkin: ${translateSubPhrase(x, 'tr')}`],
    [/^Why:\s*(.+)$/i, (_, x) => `Neden: ${translateSubPhrase(x, 'tr')}`],
    [/^What happened:\s*(.+)$/i, (_, x) => `Ne oldu: ${translateSubPhrase(x, 'tr')}`],
    [/^Exact Root Cause:\s*(.+)$/i, (_, x) => `Kesin Kök Neden: ${translateSubPhrase(x, 'tr')}`],
    [/^Auto-updated:\s*(.+)$/i, (_, x) => `Otomatik güncellendi: ${translateSubPhrase(x, 'tr')}`],
    [/^Current choice:\s*(.+?)\.\s*Click to change\.$/i, (_, x) => `Mevcut seçim: ${translateSubPhrase(x, 'tr')}. Değiştirmek için tıklayın.`],
    [/^Control in\s+(.+?)\.\s*Click to run or toggle\.$/i, (_, x) => `${translateSubPhrase(x, 'tr')} bölümündeki kontrol. Çalıştırmak veya değiştirmek için tıklayın.`],
    [/^Control in\s+(.+)\.$/i, (_, x) => `${translateSubPhrase(x, 'tr')} bölümündeki kontrol.`],
    [/^Mute\s+'(.+)'\s+pop-ups\s*\((.+)\)$/i, (_, a) => `'${translateSubPhrase(a, 'tr')}' bildirimlerini sustur (Zil çekmecesinden istediğiniz zaman açabilirsiniz)`],
    [/^What changed\s*\((\d+)\)$/i, (_, n) => `Ne değişti (${n})`],

    // Existing & Expanded Counts / Pagination
    [/^Clear All Filters(?:\s*\((\d+)\))?$/i, (_, n) => n ? `Tüm Filtreleri Temizle (${n})` : 'Tüm Filtreleri Temizle'],
    [/^Semantic Match(?:\s+(\d+)%)?$/i, (_, n) => n ? `Anlamsal Eşleşme %${n}` : 'Anlamsal Eşleşme'],
    [/^All My Games\s*\(([\d,.]+)\)$/i, (_, n) => `Tüm Oyunlarım (${n})`],
    [/^Installed\s*\(([^)]+)\)$/i, (_, x) => `Yüklü (${translateSubPhrase(x, 'tr')})`],
    [/^Cloud\s*\(([^)]+)\)$/i, (_, x) => `Bulut (${translateSubPhrase(x, 'tr')})`],
    [/^Added \/ Wishlist\s*\(([\d,.]+)\)$/i, (_, n) => `İstek Listesi (${n})`],
    [/^Not Installed \/ Cloud\s*\(([\d,.]+)\)$/i, (_, n) => `Bulut / Yüklü Değil (${n})`],
    [/^Games Library\s*\(([\d,.]+)\)$/i, (_, n) => `Oyun Kütüphanesi (${n})`],
    [/^My Music\s*\(([\d,.]+)\)$/i, (_, n) => `Müziğim (${n})`],
    [/^Albums\s*\(([\d,.]+)\)$/i, (_, n) => `Albümler (${n})`],
    [/^Songs\s*\(([\d,.]+)\)$/i, (_, n) => `Şarkılar (${n})`],
    [/^Artists\s*\(([\d,.]+)\)$/i, (_, n) => `Sanatçılar (${n})`],
    [/^Saved Online\s*\(([\d,.]+)\)$/i, (_, n) => `Kaydedilenler (${n})`],
    [/^Playlists\s*\(([\d,.]+)\)$/i, (_, n) => `Çalma Listeleri (${n})`],
    [/^Game OSTs\s*\(([\d,.]+)\)$/i, (_, n) => `Oyun Müzikleri (${n})`],
    [/^Library\s*\(([\d,.]+)\)$/i, (_, n) => `Kütüphane (${n})`],
    [/^All\s*\(([\d,.]+)\)$/i, (_, n) => `Tümü (${n})`],
    [/^Added\s*\(([\d,.]+)\)$/i, (_, n) => `Eklenen (${n})`],
    [/^Hidden\s*\(([\d,.]+)\)$/i, (_, n) => `Gizlenen (${n})`],
    [/^Achievements\s*\(([\d,.]+)\)$/i, (_, n) => `Başarımlar (${n})`],
    [/^All Applied & Feed\s*\(([\d,.]+)\)$/i, (_, n) => `Uygulananlar ve Akış (${n})`],
    [/^Downloads(?:\s*\(([\d,.]+)\))?$/i, (_, n) => n ? `İndirmeler (${n})` : 'İndirmeler'],
    [/^Watched Diary\s*\(([\d,.]+)\)$/i, (_, n) => `İzleme Günlüğü (${n})`],
    [/^([\d,.]+)\s*\/\s*([\d,.]+)\s+(films?|movies?|games?|tracks?|songs?|albums?|episodes?|series|shows?|items?|tools?|models?|chapters?|scenes?|rules?|sources?|files?|drivers?|devices?)$/i, (_, a, b, w) => `${a} / ${b} ${mapMediaNoun(w, 'tr')}`],
    [/^([\d,.]+)\s*\/\s*([\d,.]+)\s+track\(s\)$/i, (_, a, b) => `${a} / ${b} parça`],
    [/^Show All\s+([\d,.]+)\s+Matching\s+(.+)$/i, (_, n, rest) => `Eşleşen ${n} ${mapMediaNoun(rest, 'tr')} Öğesinin Tümünü Göster`],
    [/^Show All\s+([\d,.]+)\s+(.+)$/i, (_, n, rest) => `${n} ${mapMediaNoun(rest, 'tr')} Öğesinin Tümünü Göster`],
    [/^Load\s+([\d,.]+)\s+More\s+([A-Za-z]+)(?:\s*\((.+)\))?$/i, (_, n, w, p) => p ? `${n} ${mapMediaNoun(w, 'tr')} Daha Yükle (${translateSubPhrase(p, 'tr')})` : `${n} ${mapMediaNoun(w, 'tr')} Daha Yükle`],
    [/^Load\s+([\d,.]+)\s+More(?:\s*\((.+)\))?$/i, (_, n, p) => p ? `${n} Daha Yükle (${translateSubPhrase(p, 'tr')})` : `${n} Daha Yükle`],
    [/^Show More\s*\(([\d,.]+)\s+remaining\)$/i, (_, n) => `Daha Fazla Göster (${n} kaldı)`],
    [/^([\d,.]+)\s+remaining$/i, (_, n) => `${n} kaldı`],
    [/^Showing\s+([\d,.]+)\s+matching\s*[•·]\s*([\d,.]+)\s+loaded\s+of\s+([\d,.]+)$/i, (_, a, b, c) => `${a} eşleşen • ${c} içerikten ${b} yüklendi`],
    [/^Showing\s+([\d,.]+)\s+of\s+([\d,.]+)\s+(.+)$/i, (_, a, b, w) => `${b} ${mapMediaNoun(w, 'tr')} içinden ${a} gösteriliyor`],
    [/^([\d,.]+)\s+selected$/i, (_, n) => `${n} seçili`],
    [/^([\d,.]+)\s+active$/i, (_, n) => `${n} etkin`],
    [/^([\d,.]+)\s+queued$/i, (_, n) => `${n} kuyrukta`],
    [/^([\d,.]+)\s+completed$/i, (_, n) => `${n} tamamlandı`],
    [/^([\d,.]+)\s+failed$/i, (_, n) => `${n} başarısız`],
    [/^([\d,.]+)\s+paused$/i, (_, n) => `${n} duraklatıldı`],
    [/^([\d,.]+)\s+installed$/i, (_, n) => `${n} yüklü`],
    [/^([\d,.]+)\s+ready$/i, (_, n) => `${n} hazır`],
    [/^([\d,.]+)\s+missing$/i, (_, n) => `${n} eksik`],
    [/^([\d,.]+)\s+online$/i, (_, n) => `${n} çevrimiçi`],
    [/^([\d,.]+)\s+finding(?:\(s\)|s)?$/i, (_, n) => `${n} bulgu`],
    [/^([\d,.]+)\s+auto-repairable finding(?:\(s\)|s)?\s+ready\.?$/i, (_, n) => `${n} otomatik onarılabilir bulgu hazır.`],
    [/^([\d,.]+)\s+critical issue(?:\(s\)|s)?\s+found\s*[—–-]\s*exact root cause\s*&\s*1-click repair ready below\.?$/i, (_, n) => `${n} kritik sorun bulundu — kesin kök neden ve tek tıkla onarım aşağıda hazır.`],
    [/^Scanned\s+(.+?)\s+in\s+([\d,.]+)\s*ms\.?$/i, (_, dt, ms) => `${dt} tarihinde ${ms} ms içinde tarandı`],
    [/^Scanned in\s+([\d,.]+)\s*ms\.?$/i, (_, ms) => `${ms} ms içinde tarandı`],
    [/^Health:?\s*([\d,.]+)\s*\/\s*100$/i, (_, n) => `Sağlık ${n} / 100`],
    [/^(\d+)%\s+Match$/i, (_, n) => `%${n} Uyum`],

    // Download & Transfer Telemetry
    [/^Downloading(?:…|\.\.\.)?\s*(\d+(?:\.\d+)?)%$/i, (_, n) => `İniyor… %${n}`],
    [/^Paused\s*\(?(\d+(?:\.\d+)?)%\)?$/i, (_, n) => `Duraklatıldı %${n}`],
    [/^Queued\s*\(?(\d+(?:\.\d+)?)%\)?$/i, (_, n) => `Kuyrukta %${n}`],
    [/^Seeds:\s*([\d,.]+)$/i, (_, n) => `Kaynak (Seed): ${n}`],
    [/^Peers:\s*([\d,.]+)$/i, (_, n) => `Eş (Peer): ${n}`],
    [/^ETA:?\s*(.+)$/i, (_, t) => `Kalan Süre: ${t}`],
    [/^([\d,.]+)\s*MB\/s$/i, (_, n) => `${n} MB/sn`],
    [/^([\d,.]+)\s*KB\/s$/i, (_, n) => `${n} KB/sn`],
    [/^([\d,.]+)\s*GB\/s$/i, (_, n) => `${n} GB/sn`],
    [/^([\d,.]+)\s*\/\s*([\d,.]+)\s*(MB|GB|KB|TB)$/i, (_, a, b, u) => `${a} / ${b} ${u.toUpperCase()}`],
    [/^([\d,.]+)\s*(GB|MB|KB|TB)\s+free$/i, (_, n, u) => `${n} ${u.toUpperCase()} boş`],
    [/^([\d,.]+)\s*(GB|MB|KB|TB)$/i, (_, n, u) => `${n} ${u.toUpperCase()}`],
    [/^([\d,.]+)\s+local\s+eps?$/i, (_, n) => `${n} yerel bölüm`],
    [/^([\d,.]+)\s+eps?$/i, (_, n) => `${n} bölüm`],
    [/^(\d{1,3})m$/i, (_, n) => `${n} dk`],
    [/^(\d+(?:\.\d+)?)h$/i, (_, n) => `${n} sa`],
    [/^At\s+(\d{1,2}:\d{2}(?::\d{2})?)$/i, (_, t) => `Konum ${t}`],
    [/^Resume\s+(.+?)\s*\(([^)]+)\)$/i, (_, x, y) => `${x} Sürdür (${y})`],
    [/^Resume\s*\(([^)]+)\)$/i, (_, x) => `Devam Et (${x})`],
    [/^Play Next:\s*(.+)$/i, (_, x) => `Sıradakini Oynat: ${x}`],
    [/^Play Next\s*\(([^)]+)\)$/i, (_, x) => `Sıradakini Oynat (${x})`],
    [/^Download Full Album\s*\(([^)]+)\)$/i, (_, q) => `Tam Albümü İndir (${q})`],
    [/^Install via\s+(.+)$/i, (_, s) => `${s} Üzerinden Kur`],
    [/^Cycle Language\s*\(([^)]+)\)$/i, (_, s) => `Dili Değiştir (${s})`],
    [/^Language\s*->\s*(.+)$/i, (_, s) => `Dil -> ${s}`],

    // Hardware, AI & Companion Badges
    [/^Ready\s*✓$/i, () => 'Hazır ✓'],
    [/^Running in Tray\s*✓$/i, () => 'Sistem Tepsisinde Çalışıyor ✓'],
    [/^Mesh Connected\s*✓$/i, () => 'Mesh Bağlı ✓'],
    [/^Save Vault Linked\s*✓$/i, () => 'Kayıt Kasası Bağlı ✓'],
    [/^Zero-UAC Unlocked\s*✓$/i, () => 'Sıfır-UAC Etkin ✓'],
    [/^4K HDR Shaders Active\s*✓$/i, () => '4K HDR Gölgelendiriciler Etkin ✓'],
    [/^WebUI\s*\+\s*Zero-Seed\s*✓$/i, () => 'WebUI + Sıfır-Seed ✓'],
    [/^([\d,.]+)\s+tools?\s*[•·]\s*([\d,.]+)\s+chars?\s*\(~?([\d,.]+)\s+tokens?\)$/i, (_, a, b, c) => `${a} araç • ${b} karakter (~${c} token)`],
    [/^([\d,.]+)\s*hrs?\s+played$/i, (_, n) => `${n} saat oynandı`],
    [/^([\d,.]+)\s*sessions?$/i, (_, n) => `${n} oturum`],
    [/^Ach\s+([\d,.]+)\s*\/\s*([\d,.]+)$/i, (_, a, b) => `Başarım ${a}/${b}`],
    [/^AppID\s+(\d+)$/i, (_, id) => `Uygulama ID ${id}`],
    [/^\+(\d+)\s*Stores?$/i, (_, n) => `+${n} Mağaza`],
    [/^Owned Store Copies\s*\((\d+)\):?$/i, (m, n) => m.endsWith(':') ? `Sahip Olunan Mağaza Kopyaları (${n}):` : `Sahip Olunan Mağaza Kopyaları (${n})`],
    [/^([\d,.]+)\s+(games?|films?|movies?|tracks?|songs?|albums?|episodes?|shows?|items?|tools?|models?)$/i, (_, n, w) => `${n} ${mapMediaNoun(w, 'tr')}`],

    // Confirmation Dialog Dynamic Patterns
    [/^Uninstall\s+'(.+)'\s+via winget\?$/i, (_, x) => `'${x}' winget üzerinden kaldırılsın mı?`],
    [/^Uninstall\s+(.+)$/i, (_, x) => `${x} Kaldır`],
    [/^Delete configuration checkpoint\s+'(.+)'\s*\((.+)\)\?$/i, (_, a, b) => `'${a}' (${b}) yapılandırma kontrol noktası silinsin mi?`],
    [/^Restore all\s+([\d,.]+)\s+config file\(s\)\s+from\s+'(.+)'\?$/i, (_, n, a) => `'${a}' yedeğindeki tüm ${n} yapılandırma dosyası geri yüklensin mi?`],
    [/^Run\s+'(.+)'\s+across\s+([\d,.]+)\s+custom optimization\(s\)\?$/i, (_, m, n) => `'${m}' işlemi ${n} özel optimizasyon üzerinde çalıştırılsın mı?`],
    [/^Confirm Batch\s+(.+)$/i, (_, m) => `Toplu ${m} Onayla`],
    [/^Delete custom sound file\s+'(.+)'\?$/i, (_, f) => `'${f}' özel ses dosyası silinsin mi?`],
    [/^Atomically save changes to\s+'(.+)'\?$/i, (_, f) => `'${f}' dosyasındaki değişiklikler güvenli biçimde kaydedilsin mi?`],
    [/^Send a polite close request to\s+(.+)\?\s*\(Make sure unsaved work is saved\.\)$/i, (_, t) => `${t} uygulamasına nazik kapatma isteği gönderilsin mi? (Kaydedilmemiş çalışmalarınızı kontrol edin.)`],
    [/^Send polite close to\s+(.+)\?\s*\(Unsaved tabs\/docs may prompt to save\.\)$/i, (_, t) => `${t} uygulamasına nazik kapatma isteği gönderilsin mi? (Kaydedilmemiş sekmeler/belgeler kaydetme onayı isteyebilir.)`],
    [/^Set service\s+'(.+)'\s+to Manual and stop it via Windows UAC\?$/i, (_, s) => `'${s}' hizmeti Windows UAC üzerinden Elle moduna alınıp durdurulsun mu?`],
    [/^Stop Service\s+(.+)$/i, (_, s) => `${s} Hizmetini Durdur`],
    [/^Restore ALL\s+([\d,.]+)\s+quarantined hook DLL\(s\)\s+back to their game folders\?$/i, (_, n) => `Karantinadaki tüm ${n} kanca DLL dosyası oyun klasörlerine geri yüklensin mi?`],
    [/^Revert ALL\s+([\d,.]+)\s+unreverted system change\(s\)\s+in reverse chronological order\?$/i, (_, n) => `Geri alınmamış tüm ${n} sistem değişikliği ters kronolojik sırayla geri alınsın mı?`],
    [/^Rollback ONLY\s+'(.+)'\s+back to pre-optimization backups\s*\(leaving all other categories untouched\)\?$/i, (_, x) => `Diğer kategorilere dokunmadan YALNIZCA '${translateSubPhrase(x, 'tr')}' optimizasyon öncesi yedeğine geri alınsın mı?`],
    [/^Safely recycle\/clean\s+([\d,.]+)\s+selected item\(s\)\s*\(100% Recycle Bin recoverable\)\?$/i, (_, n) => `Seçili ${n} öğe güvenle temizlensin mi (%100 Geri Dönüşüm Kutusundan kurtarılabilir)?`],
    [/^Restore latest Ludusavi save snapshot for\s+"(.+)"\?$/i, (_, g) => `"${g}" için en son Ludusavi kayıt yedeği geri yüklensin mi?`],
    [/^Delete saved prompt preset\s+"(.+)"\?$/i, (_, p) => `"${p}" kayıtlı komut şablonu silinsin mi?`],
    [/^Permanently delete local AI model\s+'(.+)'\s+from disk\?$/i, (_, f) => `'${f}' yerel YZ modeli diskten kalıcı olarak silinsin mi?`],
    [/^Clear ALL\s+([\d,.]+)\s+items from\s+'(.+)'\?\s*\(Media files remain untouched\.\)$/i, (_, n, c) => `'${c}' koleksiyonundaki tüm ${n} öğe temizlensin mi? (Medya dosyalarına dokunulmaz.)`],
    [/^Reset ONLY\s+'(.+)'\s+back to hardware-optimal defaults\?$/i, (_, x) => `YALNIZCA '${translateSubPhrase(x, 'tr')}' donanıma en uygun varsayılanlara sıfırlansın mı?`],
    [/^Reset ALL saved custom Auto-Tune overrides in\s+'(.+)'\s+back to hardware auto-detection\?$/i, (_, d) => `'${d}' içindeki kayıtlı tüm özel Otomatik Ayar geçersiz kılmaları donanım algılamasına sıfırlansın mı?`],
    [/^Cancel all\s+([\d,.]+)\s+active\/queued download\(s\)\?$/i, (_, n) => `Etkin veya kuyruktaki tüm ${n} indirme iptal edilsin mi?`],
    [/^Full Game Re-Download\s*[—–-]\s*(.+)$/i, (_, g) => `Tam Oyun Yeniden İndirme — ${g}`],
    [/^Run REAL system rollback script\s+'(.+)'\?$/i, (_, f) => `'${f}' gerçek sistem geri alma betiği çalıştırılsın mı?`],
    [/^Run Rollback Script\s*\((.+)\)$/i, (_, f) => `Geri Alma Betiğini Çalıştır (${f})`],
    [/^Clear\s+(.+)\?$/i, (_, x) => `${translateSubPhrase(x, 'tr')} temizlensin mi?`],
    [/^(Delete|Remove|Reset|Restore|Rollback|Clear|Save|Close)\s+(.+)$/i, (m, verb, rest) => {
      const v = verb.toLowerCase();
      const obj = translateSubPhrase(rest, 'tr');
      if (obj === rest && /\s/.test(rest) && !/^['"`0-9]/.test(rest)) return m;
      if (v === 'delete') return `${obj} Sil`;
      if (v === 'remove') return `${obj} Kaldır`;
      if (v === 'reset') return `${obj} Sıfırla`;
      if (v === 'restore') return `${obj} Geri Yükle`;
      if (v === 'rollback') return `${obj} Geri Al`;
      if (v === 'clear') return `${obj} Temizle`;
      if (v === 'save') return `${obj} Kaydet`;
      return `${obj} Kapat`;
    }],

    // Common Dynamic Toasts (notify)
    [/^Started downloading\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `${x} indirilmeye başlandı…`],
    [/^Finished downloading\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `${x} indirmesi tamamlandı!`],
    [/^Copied\s+(.+?)\s+to clipboard([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} panoya kopyalandı${p || '!'}`],
    [/^Copied to clipboard([.!]*)$/i, (_, p) => `Panoya kopyalandı${p || '!'}`],
    [/^Moved\s+'([^']+)'\s+to\s+(.+?)([.!]*)$/i, (_, a, b, p) => `'${a}', ${translateSubPhrase(b, 'tr')} konumuna taşındı${p || '.'}`],
    [/^Moved\s+(.+?)\s+to\s+(.+?)([.!]*)$/i, (_, a, b, p) => `${translateSubPhrase(a, 'tr')}, ${translateSubPhrase(b, 'tr')} konumuna taşındı${p || '.'}`],
    [/^Added\s+(.+?)\s+to\s+(.+?)([.!]*)$/i, (_, a, b, p) => `${translateSubPhrase(a, 'tr')}, ${translateSubPhrase(b, 'tr')} içine eklendi${p || '.'}`],
    [/^Removed\s+(.+?)\s+from\s+(.+?)([.!]*)$/i, (_, a, b, p) => `${translateSubPhrase(a, 'tr')}, ${translateSubPhrase(b, 'tr')} içinden kaldırıldı${p || '.'}`],
    [/^Starting\s+(.+?)\s+installer for\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, s, g) => `${g} için ${s} kurucusu başlatılıyor…`],
    [/^Searching Hydra \+ Custom JSON download sources for\s+'(.+?)'(?:…|\.\.\.)?$/i, (_, t) => `'${t}' için Hydra + Özel JSON indirme kaynakları aranıyor…`],
    [/^Connecting wireless stream for\s+'(.+?)'\s+to Smart TV(?:…|\.\.\.)?$/i, (_, t) => `'${t}' için Akıllı TV kablosuz yayını bağlanıyor…`],
    [/^Fetching live Metacritic Metascore for\s+(.+?)(?:…|\.\.\.)?$/i, (_, t) => `${t} için canlı Metacritic puanı getiriliyor…`],
    [/^Auto-tuning\s+(.+?)\s+for\s+(.+?)(?:…|\.\.\.)?$/i, (_, what, item) => `${item} için ${translateSubPhrase(what, 'tr')} otomatik ayarlanıyor…`],
    [/^Auto-tuning\s*&\s*(playing|launching)\s+(.+?)(?:…|\.\.\.)?$/i, (_, act, item) => `${item} otomatik ayarlanıp ${act.toLowerCase() === 'playing' ? 'oynatılıyor' : 'başlatılıyor'}…`],
    [/^Opened\s+(.+)$/i, (_, x) => `${translateSubPhrase(x, 'tr')} açıldı`],
    [/^Back to\s+(.+)$/i, (_, x) => `${translateSubPhrase(x, 'tr')} sayfasına dönüldü`],
    [/^Forward to\s+(.+)$/i, (_, x) => `${translateSubPhrase(x, 'tr')} sayfasına ilerletildi`],
    [/^Could not\s+([^:]+):\s*(.+)$/i, (_, act, err) => `İşlem başarısız (${translateSubPhrase(act, 'tr')}): ${err}`],
    [/^Launch error:\s*(.+)$/i, (_, err) => `Başlatma hatası: ${err}`],
    [/^Saved\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} kaydedildi${p || '.'}`],
    [/^Applied\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} uygulandı${p || '.'}`],
    [/^Reverted\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} geri alındı${p || '.'}`],
    [/^Updated\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} güncellendi${p || '.'}`],
    [/^Deleted\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} silindi${p || '.'}`],
    [/^Restored\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} geri yüklendi${p || '.'}`],
    [/^Cleared\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} temizlendi${p || '.'}`],
    [/^Created\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} oluşturuldu${p || '.'}`],
    [/^Configured\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} yapılandırıldı${p || '.'}`],
    [/^Uninstalled\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} kaldırıldı${p || '.'}`],
    [/^Started\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} başlatıldı${p || '.'}`],
    [/^Stopped\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} durduruldu${p || '.'}`],
    [/^Queued\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'tr')} kuyruğa eklendi${p || '.'}`],
    [/^Scanning\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `${translateSubPhrase(x, 'tr')} taranıyor…`],
    [/^Fetching\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `${translateSubPhrase(x, 'tr')} getiriliyor…`],
    [/^Searching\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `${translateSubPhrase(x, 'tr')} aranıyor…`],
    [/^Starting\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `${translateSubPhrase(x, 'tr')} başlatılıyor…`],
    [/^Opening\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `${translateSubPhrase(x, 'tr')} açılıyor…`],
    [/^Activating\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `${translateSubPhrase(x, 'tr')} etkinleştiriliyor…`],
    [/^Running\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `${translateSubPhrase(x, 'tr')} çalıştırılıyor…`]
  ],
  de: [
    // Timestamped Activity Strip & Runtime Count Badges
    [/^\[(\d{2}:\d{2}:\d{2})\]\s+\[([^\]]+)\]\s+(.+)$/, (_, ts, scope, rest) => {
      const hasDash = /\s+--$/.test(rest);
      const clean = hasDash ? rest.replace(/\s+--$/, '') : rest;
      return `[${ts}] [${translateSubPhrase(scope, 'de')}] ${translateSubPhrase(clean, 'de')}${hasDash ? ' --' : ''}`;
    }],
    [/^\[(\d{2}:\d{2}:\d{2})\]\s+(.+)$/, (_, ts, rest) => `[${ts}] ${translateSubPhrase(rest, 'de')}`],
    [/^This Month\s*\(([^)]+)\)$/i, (_, c) => `Diesen Monat (${c})`],
    [/^Connected\s*\(([\d,.]+)\)$/i, (_, n) => `Verbunden (${n})`],
    [/^Disconnected\s*\(([\d,.]+)\)$/i, (_, n) => `Getrennt (${n})`],
    [/^Scoped Token\s*\(([^)]+)\)$/i, (_, id) => `Raum-Token (${id})`],
    [/^Building 1-File All-in-One Friend \.EXE for\s+(.+?)\s*\((.+)\)\.{0,3}$/i, (_, name) => `Erstelle Einzeldatei-Freundes-.EXE für ${name} (ohne persönlichen Verlauf, mit Raum-Token & Paket)…`],
    [/^Built single-file Friend installer\s+'([^']+)'\s*\(([^)]+)\)!?$/i, (_, fn, info) => `Einzeldatei-Freundes-Installer '${fn}' erstellt (${info})!`],
    [/^Friend \.EXE build failed:\s*(.+)$/i, (_, err) => `Freundes-.EXE-Erstellung fehlgeschlagen: ${err}`],
    [/^Cached\s+([\d,.]+)\s+public Steam achievements for AppID\s+(\d+)\.?$/i, (_, n, id) => `${n} öffentliche Steam-Erfolge für App-ID ${id} zwischengespeichert.`],
    [/^Tools\s*&\s*MCP\s*\(([^)]+)\)$/i, (_, c) => `Werkzeuge & MCP (${c})`],
    [/^([\d,.]+)\s+OST Albums$/i, (_, n) => `${n} Soundtrack-Alben`],
    [/^([\d,.]+)\s+Built-In Tools(?:\s*\(Click for Guide\))?$/i, (m, n) => m.includes('(') ? `${n} integrierte Werkzeuge (Klicken für Handbuch)` : `${n} integrierte Werkzeuge`],
    [/^All In-Progress\s*\(([^)]+)\)$/i, (_, c) => `Alle laufenden (${c})`],
    [/^No loaded films matched your active filters\s*\(([\d,.]+)\s+scanned\)\.?$/i, (_, n) => `Keine geladenen Filme entsprechen Ihren aktiven Filtern (${n} geprüft).`],
    [/^No TV series matched your active filters\s*\(([\d,.]+)\s+scanned\)\.?$/i, (_, n) => `Keine Serien entsprechen Ihren aktiven Filtern (${n} geprüft).`],
    [/^No loaded albums matched your active filters\s*\(([\d,.]+)\s+scanned\)\.?$/i, (_, n) => `Keine geladenen Alben entsprechen Ihren aktiven Filtern (${n} geprüft).`],
    [/^Cover-art poster wall of all\s+([\d,.]+)\s+owned 2-player games\s*\(([\d,.]+)\s+Installed\s*\+\s*([\d,.]+)\s+Cloud Ready\)\s+with Metacritic MC, Auto-Optimal Settings\s*&\s*multi-display split setups\.$/i, (_, a, b, c) => `Posterwand aller ${a} eigenen 2-Spieler-Titel (${b} installiert + ${c} Cloud-bereit) mit Metacritic-Wertung, optimalen Einstellungen & Multi-Monitor-Split-Setups.`],
    [/^Universal Game\s*&\s*DRM-Free Update Center\s*\(([\d,.]+)\s+Installed Games\)$/i, (_, n) => `Universelles Spiel- & DRM-Free-Update-Center (${n} installierte Spiele)`],
    [/^1-Click Patch Deltas Only\s*\(([\d,.]+)\)$/i, (_, n) => `1-Klick Nur Delta-Patches (${n})`],
    [/^1\.\s*Version\s*&\s*Update Scanner\s*\(([\d,.]+)\)$/i, (_, n) => `1. Versions- & Update-Scanner (${n})`],
    [/^3\.\s*Active Update Jobs\s*\(([\d,.]+)\)$/i, (_, n) => `3. Aktive Update-Aufträge (${n})`],
    [/^4\.\s*Update Ledger\s*&\s*1-Click Rollback\s*\(([\d,.]+)\)$/i, (_, n) => `4. Update-Verlauf & 1-Klick-Rollback (${n})`],
    [/^Apply Drop Folder Now\s*\(([\d,.]+)\)$/i, (_, n) => `Drop-Ordner jetzt anwenden (${n})`],
    [/^All Installed\s*\(([\d,.]+)\)$/i, (_, n) => `Alle installierten (${n})`],
    [/^All Updates\s*\(([\d,.]+)\)$/i, (_, n) => `Alle Updates (${n})`],
    [/^All Series\s*\(([\d,.]+)\)$/i, (_, n) => `Alle Serien (${n})`],
    [/^All\s+([\d,.]+k\+)\s+Games$/i, (_, n) => `Alle ${n} Spiele`],
    [/^Auto Save Timeline\s*\(([\d,.]+)\)$/i, (_, n) => `Automatische Spielstand-Zeitleiste (${n})`],
    [/^Point-in-Time Save Timeline\s*\(([\d,.]+)\s+Snapshots across\s+([\d,.]+)\s+Games\)$/i, (_, a, b) => `Spielstand-Zeitleiste (${a} Sicherungen über ${b} Spiele)`],
    [/^([\d,.]+)\s+Local Vault\s*[•·]\s*([\d,.]+)\s+Added\s*\(Not Downloaded\)$/i, (_, a, b) => `${a} Lokal vorhanden • ${b} Gemerkt (nicht heruntergeladen)`],
    [/^Download 4K MKV to\s+(.+)$/i, (_, p) => `4K-MKV herunterladen nach ${p}`],
    [/^Game Updates Available\s*[—–-]\s*All Stores\s*&\s*DRM-Free\s*\(([\d,.]+)\)$/i, (_, n) => `Verfügbare Spiel-Updates — Alle Stores & DRM-Free (${n})`],
    [/^Smart Changed-Files Sync\s*\(([\d,.]+)\)$/i, (_, n) => `Intelligente Differenz-Synchronisierung (${n})`],
    [/^Recently Downloaded Across All Libraries\s*\(([\d,.]+)\)$/i, (_, n) => `Kürzlich heruntergeladen in allen Bibliotheken (${n})`],
    [/^\(?([\d,.]+)\s+non-Steam installed games tracked\s*[•·]\s*(?:Save\s*)?&\s*RenoDX HDR Mod Shield active on in-place patches\)?\.?$/i, (_, n) => `(${n} installierte Nicht-Steam-Spiele überwacht • Spielstand- & RenoDX-HDR-Schutz bei Direkt-Patches aktiv).`],
    [/^All Devices Mixer\s*\(([\d,.]+)\s+Out\s*\/\s*([\d,.]+)\s+In\)$/i, (_, a, b) => `Alle-Geräte-Mixer (${a} Ausgänge / ${b} Eingänge)`],
    [/^([\d,.]+)\s+active screen\(s\)$/i, (_, n) => `${n} aktive Bildschirme`],
    [/^Select Visible\s*\(([\d,.]+)\)$/i, (_, n) => `Sichtbare auswählen (${n})`],
    [/^Bulk Devices\s*\(([^)]+)\):?$/i, (_, c) => `Mehrfachauswahl Geräte (${translateSubPhrase(c, 'de')}):`],
    [/^Music\s*&\s*OSTs\s*\(([\d,.]+)\)$/i, (_, n) => `Musik & Soundtracks (${n})`],
    [/^3-Gate Games\s*\(([\d,.]+)\)$/i, (_, n) => `3-Stufen-Spielprüfung (${n})`],
    [/^Clean All Safe Caches\s*\(([^)]+)\)$/i, (_, sz) => `Alle sicheren Caches bereinigen (${sz})`],
    [/^Empty All Recycle Bins\s*\(([^)]+)\)$/i, (_, sz) => `Alle Papierkörbe leeren (${sz})`],
    [/^Large Leftover Archives\s*&\s*Installers Across All Drives\s*\(([^)]+)\)$/i, (_, info) => `Große Rest-Archive & Installer auf allen Laufwerken (${info})`],
    [/^All\s+([\d,.]+)\s+Tools\s*&\s*Pros\/Cons$/i, (_, n) => `Alle ${n} Werkzeuge & Vor-/Nachteile`],
    [/^([\d,.]+)\s+Games Merged$/i, (_, n) => `${n} Spiele zusammengeführt`],
    [/^([\d,.]+)\s+Movies Indexed$/i, (_, n) => `${n} Filme indexiert`],
    [/^∞\s*Auto-Scroll\s*\(([\d,.]+)\/Batch\)\s+Active$/i, (_, n) => `∞ Auto-Scroll (${n}/Stapel) aktiv`],
    [/^Zero black boxes:\s*inspect your\s+([\d,.]+\+?)\s*hr gaming\/cinema\/music profile,\s*Couple Watched Diary,\s*configurable White-Box recommendation weights,\s*and Game\s*&\s*Film ML dashboards\.$/i, (_, h) => `Keine Blackbox: Analysieren Sie Ihr ${h}-Stunden-Gaming-/Kino-/Musikprofil, gemeinsames Filmtagebuch, transparente Empfehlungsgewichte und Spiel- & Film-Analysen.`],
    [/^(.+?)\s*\((\d+\.\d+\.\d+\.\d+)\)\s+is currently in deep standby or offline from Wi-Fi\.([\s\S]*)$/i, (_, tv, ip) => `${tv} (${ip}) befindet sich derzeit im Tiefschlaf oder ist nicht mit dem WLAN verbunden. Das Umschalten unter Windows trennt das HDMI-Signal sofort; automatisches WebOS-Ausschalten & Wake-on-Wi-Fi erfordern eine aktive WLAN-Verbindung des Fernsehers.`],
    [/^Scoped Token Minted\s*\(([^)]+)\)$/i, (_, id) => `Raum-Token erstellt (${id})`],

    // Recursive Label:Value prefixes
    [/^Sort:\s*(.+)$/i, (_, x) => `Sortieren: ${translateSubPhrase(x, 'de')}`],
    [/^Group:\s*(.+)$/i, (_, x) => `Gruppieren: ${translateSubPhrase(x, 'de')}`],
    [/^Filter:\s*(.+)$/i, (_, x) => `Filter: ${translateSubPhrase(x, 'de')}`],
    [/^View:\s*(.+)$/i, (_, x) => `Ansicht: ${translateSubPhrase(x, 'de')}`],
    [/^Status:\s*(.+)$/i, (_, x) => `Status: ${translateSubPhrase(x, 'de')}`],
    [/^Mode:\s*(.+)$/i, (_, x) => `Modus: ${translateSubPhrase(x, 'de')}`],
    [/^Source:\s*(.+)$/i, (_, x) => `Quelle: ${translateSubPhrase(x, 'de')}`],
    [/^Engine:\s*(.+)$/i, (_, x) => `Engine: ${translateSubPhrase(x, 'de')}`],
    [/^Active:\s*(.+)$/i, (_, x) => `Aktiv: ${translateSubPhrase(x, 'de')}`],
    [/^Why:\s*(.+)$/i, (_, x) => `Warum: ${translateSubPhrase(x, 'de')}`],
    [/^What happened:\s*(.+)$/i, (_, x) => `Was passiert ist: ${translateSubPhrase(x, 'de')}`],
    [/^Exact Root Cause:\s*(.+)$/i, (_, x) => `Genaue Ursache: ${translateSubPhrase(x, 'de')}`],
    [/^Auto-updated:\s*(.+)$/i, (_, x) => `Automatisch aktualisiert: ${translateSubPhrase(x, 'de')}`],
    [/^Current choice:\s*(.+?)\.\s*Click to change\.$/i, (_, x) => `Aktuelle Auswahl: ${translateSubPhrase(x, 'de')}. Klicken zum Ändern.`],
    [/^Control in\s+(.+?)\.\s*Click to run or toggle\.$/i, (_, x) => `Steuerelement in ${translateSubPhrase(x, 'de')}. Klicken zum Ausführen oder Umschalten.`],
    [/^Control in\s+(.+)\.$/i, (_, x) => `Steuerelement in ${translateSubPhrase(x, 'de')}.`],
    [/^Mute\s+'(.+)'\s+pop-ups\s*\((.+)\)$/i, (_, a) => `'${translateSubPhrase(a, 'de')}'-Pop-Ups stummschalten (jederzeit im Glockenmenü aktivierbar)`],
    [/^What changed\s*\((\d+)\)$/i, (_, n) => `Änderungen (${n})`],

    // Existing & Expanded Counts / Pagination
    [/^Clear All Filters(?:\s*\((\d+)\))?$/i, (_, n) => n ? `Alle Filter zurücksetzen (${n})` : 'Alle Filter zurücksetzen'],
    [/^Semantic Match(?:\s+(\d+)%)?$/i, (_, n) => n ? `Semantischer Treffer ${n}%` : 'Semantischer Treffer'],
    [/^All My Games\s*\(([\d,.]+)\)$/i, (_, n) => `Alle Spiele (${n})`],
    [/^Installed\s*\(([^)]+)\)$/i, (_, x) => `Installiert (${translateSubPhrase(x, 'de')})`],
    [/^Cloud\s*\(([^)]+)\)$/i, (_, x) => `Cloud (${translateSubPhrase(x, 'de')})`],
    [/^Added \/ Wishlist\s*\(([\d,.]+)\)$/i, (_, n) => `Wunschliste (${n})`],
    [/^Not Installed \/ Cloud\s*\(([\d,.]+)\)$/i, (_, n) => `Nicht installiert / Cloud (${n})`],
    [/^Games Library\s*\(([\d,.]+)\)$/i, (_, n) => `Spielebibliothek (${n})`],
    [/^My Music\s*\(([\d,.]+)\)$/i, (_, n) => `Meine Musik (${n})`],
    [/^Albums\s*\(([\d,.]+)\)$/i, (_, n) => `Alben (${n})`],
    [/^Songs\s*\(([\d,.]+)\)$/i, (_, n) => `Titel (${n})`],
    [/^Artists\s*\(([\d,.]+)\)$/i, (_, n) => `Künstler (${n})`],
    [/^Saved Online\s*\(([\d,.]+)\)$/i, (_, n) => `Gemerkt (${n})`],
    [/^Playlists\s*\(([\d,.]+)\)$/i, (_, n) => `Playlists (${n})`],
    [/^Game OSTs\s*\(([\d,.]+)\)$/i, (_, n) => `Spiele-Soundtracks (${n})`],
    [/^Library\s*\(([\d,.]+)\)$/i, (_, n) => `Bibliothek (${n})`],
    [/^All\s*\(([\d,.]+)\)$/i, (_, n) => `Alle (${n})`],
    [/^Added\s*\(([\d,.]+)\)$/i, (_, n) => `Gemerkt (${n})`],
    [/^Hidden\s*\(([\d,.]+)\)$/i, (_, n) => `Ausgeblendet (${n})`],
    [/^Achievements\s*\(([\d,.]+)\)$/i, (_, n) => `Erfolge (${n})`],
    [/^All Applied & Feed\s*\(([\d,.]+)\)$/i, (_, n) => `Alle Änderungen & Verlauf (${n})`],
    [/^Downloads(?:\s*\(([\d,.]+)\))?$/i, (_, n) => n ? `Downloads (${n})` : 'Downloads'],
    [/^Watched Diary\s*\(([\d,.]+)\)$/i, (_, n) => `Filmtagebuch (${n})`],
    [/^([\d,.]+)\s*\/\s*([\d,.]+)\s+(films?|movies?|games?|tracks?|songs?|albums?|episodes?|series|shows?|items?|tools?|models?|chapters?|scenes?|rules?|sources?|files?|drivers?|devices?)$/i, (_, a, b, w) => `${a} / ${b} ${mapMediaNoun(w, 'de')}`],
    [/^([\d,.]+)\s*\/\s*([\d,.]+)\s+track\(s\)$/i, (_, a, b) => `${a} / ${b} Titel`],
    [/^Show All\s+([\d,.]+)\s+Matching\s+(.+)$/i, (_, n, rest) => `Alle ${n} passenden ${mapMediaNoun(rest, 'de')} anzeigen`],
    [/^Show All\s+([\d,.]+)\s+(.+)$/i, (_, n, rest) => `Alle ${n} ${mapMediaNoun(rest, 'de')} anzeigen`],
    [/^Load\s+([\d,.]+)\s+More\s+([A-Za-z]+)(?:\s*\((.+)\))?$/i, (_, n, w, p) => p ? `${n} weitere ${mapMediaNoun(w, 'de')} laden (${translateSubPhrase(p, 'de')})` : `${n} weitere ${mapMediaNoun(w, 'de')} laden`],
    [/^Load\s+([\d,.]+)\s+More(?:\s*\((.+)\))?$/i, (_, n, p) => p ? `${n} weitere laden (${translateSubPhrase(p, 'de')})` : `${n} weitere laden`],
    [/^Show More\s*\(([\d,.]+)\s+remaining\)$/i, (_, n) => `Mehr anzeigen (${n} verbleibend)`],
    [/^([\d,.]+)\s+remaining$/i, (_, n) => `${n} verbleibend`],
    [/^Showing\s+([\d,.]+)\s+matching\s*[•·]\s*([\d,.]+)\s+loaded\s+of\s+([\d,.]+)$/i, (_, a, b, c) => `${a} Treffer • ${b} von ${c} geladen`],
    [/^Showing\s+([\d,.]+)\s+of\s+([\d,.]+)\s+(.+)$/i, (_, a, b, w) => `${a} von ${b} ${mapMediaNoun(w, 'de')} angezeigt`],
    [/^([\d,.]+)\s+selected$/i, (_, n) => `${n} ausgewählt`],
    [/^([\d,.]+)\s+active$/i, (_, n) => `${n} aktiv`],
    [/^([\d,.]+)\s+queued$/i, (_, n) => `${n} eingereiht`],
    [/^([\d,.]+)\s+completed$/i, (_, n) => `${n} abgeschlossen`],
    [/^([\d,.]+)\s+failed$/i, (_, n) => `${n} fehlgeschlagen`],
    [/^([\d,.]+)\s+paused$/i, (_, n) => `${n} pausiert`],
    [/^([\d,.]+)\s+installed$/i, (_, n) => `${n} installiert`],
    [/^([\d,.]+)\s+ready$/i, (_, n) => `${n} bereit`],
    [/^([\d,.]+)\s+missing$/i, (_, n) => `${n} fehlend`],
    [/^([\d,.]+)\s+online$/i, (_, n) => `${n} online`],
    [/^([\d,.]+)\s+finding(?:\(s\)|s)?$/i, (_, n) => `${n} ${n === '1' ? 'Befund' : 'Befunde'}`],
    [/^([\d,.]+)\s+auto-repairable finding(?:\(s\)|s)?\s+ready\.?$/i, (_, n) => `${n} automatisch reparierbare ${n === '1' ? 'Befund' : 'Befunde'} bereit.`],
    [/^([\d,.]+)\s+critical issue(?:\(s\)|s)?\s+found\s*[—–-]\s*exact root cause\s*&\s*1-click repair ready below\.?$/i, (_, n) => `${n} kritische ${n === '1' ? 'Problem' : 'Probleme'} gefunden — genaue Ursache & 1-Klick-Reparatur unten bereit.`],
    [/^Scanned\s+(.+?)\s+in\s+([\d,.]+)\s*ms\.?$/i, (_, dt, ms) => `Gescannt am ${dt} in ${ms} ms`],
    [/^Scanned in\s+([\d,.]+)\s*ms\.?$/i, (_, ms) => `Gescannt in ${ms} ms`],
    [/^Health:?\s*([\d,.]+)\s*\/\s*100$/i, (_, n) => `Zustand ${n} / 100`],
    [/^(\d+)%\s+Match$/i, (_, n) => `${n}% Treffer`],

    // Download & Transfer Telemetry
    [/^Downloading(?:…|\.\.\.)?\s*(\d+(?:\.\d+)?)%$/i, (_, n) => `Lädt herunter… ${n}%`],
    [/^Paused\s*\(?(\d+(?:\.\d+)?)%\)?$/i, (_, n) => `Pausiert ${n}%`],
    [/^Queued\s*\(?(\d+(?:\.\d+)?)%\)?$/i, (_, n) => `Eingereiht ${n}%`],
    [/^Seeds:\s*([\d,.]+)$/i, (_, n) => `Seeds: ${n}`],
    [/^Peers:\s*([\d,.]+)$/i, (_, n) => `Peers: ${n}`],
    [/^ETA:?\s*(.+)$/i, (_, t) => `Restzeit ${t}`],
    [/^([\d,.]+)\s*MB\/s$/i, (_, n) => `${n} MB/s`],
    [/^([\d,.]+)\s*KB\/s$/i, (_, n) => `${n} KB/s`],
    [/^([\d,.]+)\s*GB\/s$/i, (_, n) => `${n} GB/s`],
    [/^([\d,.]+)\s*\/\s*([\d,.]+)\s*(MB|GB|KB|TB)$/i, (_, a, b, u) => `${a} / ${b} ${u.toUpperCase()}`],
    [/^([\d,.]+)\s*(GB|MB|KB|TB)\s+free$/i, (_, n, u) => `${n} ${u.toUpperCase()} frei`],
    [/^([\d,.]+)\s*(GB|MB|KB|TB)$/i, (_, n, u) => `${n} ${u.toUpperCase()}`],
    [/^([\d,.]+)\s+local\s+eps?$/i, (_, n) => `${n} lokale Folgen`],
    [/^([\d,.]+)\s+eps?$/i, (_, n) => `${n} Folgen`],
    [/^(\d{1,3})m$/i, (_, n) => `${n} Min.`],
    [/^(\d+(?:\.\d+)?)h$/i, (_, n) => `${n} Std.`],
    [/^At\s+(\d{1,2}:\d{2}(?::\d{2})?)$/i, (_, t) => `Bei ${t}`],
    [/^Resume\s+(.+?)\s*\(([^)]+)\)$/i, (_, x, y) => `${x} fortsetzen (${y})`],
    [/^Resume\s*\(([^)]+)\)$/i, (_, x) => `Fortsetzen (${x})`],
    [/^Play Next:\s*(.+)$/i, (_, x) => `Als Nächstes: ${x}`],
    [/^Play Next\s*\(([^)]+)\)$/i, (_, x) => `Als Nächstes (${x})`],
    [/^Download Full Album\s*\(([^)]+)\)$/i, (_, q) => `Ganzes Album laden (${q})`],
    [/^Install via\s+(.+)$/i, (_, s) => `Über ${s} installieren`],
    [/^Cycle Language\s*\(([^)]+)\)$/i, (_, s) => `Sprache wechseln (${s})`],
    [/^Language\s*->\s*(.+)$/i, (_, s) => `Sprache -> ${s}`],

    // Hardware, AI & Companion Badges
    [/^Ready\s*✓$/i, () => 'Bereit ✓'],
    [/^Running in Tray\s*✓$/i, () => 'Läuft im System-Tray ✓'],
    [/^Mesh Connected\s*✓$/i, () => 'Mesh verbunden ✓'],
    [/^Save Vault Linked\s*✓$/i, () => 'Save-Tresor verknüpft ✓'],
    [/^Zero-UAC Unlocked\s*✓$/i, () => 'Zero-UAC entsperrt ✓'],
    [/^4K HDR Shaders Active\s*✓$/i, () => '4K-HDR-Shader aktiv ✓'],
    [/^WebUI\s*\+\s*Zero-Seed\s*✓$/i, () => 'WebUI + Zero-Seed ✓'],
    [/^([\d,.]+)\s+tools?\s*[•·]\s*([\d,.]+)\s+chars?\s*\(~?([\d,.]+)\s+tokens?\)$/i, (_, a, b, c) => `${a} Werkzeuge • ${b} Zeichen (~${c} Tokens)`],
    [/^([\d,.]+)\s*hrs?\s+played$/i, (_, n) => `${n} Std. gespielt`],
    [/^([\d,.]+)\s*sessions?$/i, (_, n) => `${n} ${n === '1' ? 'Sitzung' : 'Sitzungen'}`],
    [/^Ach\s+([\d,.]+)\s*\/\s*([\d,.]+)$/i, (_, a, b) => `Erfolge ${a}/${b}`],
    [/^AppID\s+(\d+)$/i, (_, id) => `App-ID ${id}`],
    [/^\+(\d+)\s*Stores?$/i, (_, n) => `+${n} ${n === '1' ? 'Store' : 'Stores'}`],
    [/^Owned Store Copies\s*\((\d+)\):?$/i, (m, n) => m.endsWith(':') ? `Vorhandene Store-Versionen (${n}):` : `Vorhandene Store-Versionen (${n})`],
    [/^([\d,.]+)\s+(games?|films?|movies?|tracks?|songs?|albums?|episodes?|shows?|items?|tools?|models?)$/i, (_, n, w) => `${n} ${mapMediaNoun(w, 'de')}`],

    // Confirmation Dialog Dynamic Patterns
    [/^Uninstall\s+'(.+)'\s+via winget\?$/i, (_, x) => `'${x}' über winget deinstallieren?`],
    [/^Uninstall\s+(.+)$/i, (_, x) => `${x} deinstallieren`],
    [/^Delete configuration checkpoint\s+'(.+)'\s*\((.+)\)\?$/i, (_, a, b) => `Konfigurations-Checkpoint '${a}' (${b}) löschen?`],
    [/^Restore all\s+([\d,.]+)\s+config file\(s\)\s+from\s+'(.+)'\?$/i, (_, n, a) => `Alle ${n} Konfigurationsdateien aus '${a}' wiederherstellen?`],
    [/^Run\s+'(.+)'\s+across\s+([\d,.]+)\s+custom optimization\(s\)\?$/i, (_, m, n) => `'${m}' für ${n} eigene Optimierung(en) ausführen?`],
    [/^Confirm Batch\s+(.+)$/i, (_, m) => `Stapel-${m} bestätigen`],
    [/^Delete custom sound file\s+'(.+)'\?$/i, (_, f) => `Eigene Sounddatei '${f}' löschen?`],
    [/^Atomically save changes to\s+'(.+)'\?$/i, (_, f) => `Änderungen an '${f}' atomar speichern?`],
    [/^Send a polite close request to\s+(.+)\?\s*\(Make sure unsaved work is saved\.\)$/i, (_, t) => `Höfliche Schließanfrage an ${t} senden? (Bitte ungespeicherte Arbeit vorher sichern.)`],
    [/^Send polite close to\s+(.+)\?\s*\(Unsaved tabs\/docs may prompt to save\.\)$/i, (_, t) => `Schließanfrage an ${t} senden? (Ungespeicherte Tabs/Dokumente fragen ggf. nach.)`],
    [/^Set service\s+'(.+)'\s+to Manual and stop it via Windows UAC\?$/i, (_, s) => `Dienst '${s}' per Windows-UAC auf Manuell setzen und beenden?`],
    [/^Stop Service\s+(.+)$/i, (_, s) => `Dienst ${s} beenden`],
    [/^Restore ALL\s+([\d,.]+)\s+quarantined hook DLL\(s\)\s+back to their game folders\?$/i, (_, n) => `ALLE ${n} isolierten Hook-DLLs zurück in ihre Spieleordner wiederherstellen?`],
    [/^Revert ALL\s+([\d,.]+)\s+unreverted system change\(s\)\s+in reverse chronological order\?$/i, (_, n) => `ALLE ${n} offenen Systemänderungen in umgekehrter Reihenfolge zurücksetzen?`],
    [/^Rollback ONLY\s+'(.+)'\s+back to pre-optimization backups\s*\(leaving all other categories untouched\)\?$/i, (_, x) => `NUR '${translateSubPhrase(x, 'de')}' auf die Sicherung vor der Optimierung zurücksetzen (alle anderen Kategorien bleiben unberührt)?`],
    [/^Safely recycle\/clean\s+([\d,.]+)\s+selected item\(s\)\s*\(100% Recycle Bin recoverable\)\?$/i, (_, n) => `${n} ausgewählte Elemente sicher bereinigen (100 % über den Papierkorb wiederherstellbar)?`],
    [/^Restore latest Ludusavi save snapshot for\s+"(.+)"\?$/i, (_, g) => `Neuesten Ludusavi-Spielstand für "${g}" wiederherstellen?`],
    [/^Delete saved prompt preset\s+"(.+)"\?$/i, (_, p) => `Gespeicherte Prompt-Vorlage "${p}" löschen?`],
    [/^Permanently delete local AI model\s+'(.+)'\s+from disk\?$/i, (_, f) => `Lokales KI-Modell '${f}' dauerhaft vom Laufwerk löschen?`],
    [/^Clear ALL\s+([\d,.]+)\s+items from\s+'(.+)'\?\s*\(Media files remain untouched\.\)$/i, (_, n, c) => `ALLE ${n} Einträge aus '${c}' entfernen? (Mediendateien bleiben erhalten.)`],
    [/^Reset ONLY\s+'(.+)'\s+back to hardware-optimal defaults\?$/i, (_, x) => `NUR '${translateSubPhrase(x, 'de')}' auf hardwareoptimale Standardwerte zurücksetzen?`],
    [/^Reset ALL saved custom Auto-Tune overrides in\s+'(.+)'\s+back to hardware auto-detection\?$/i, (_, d) => `ALLE gespeicherten eigenen Auto-Tune-Profile in '${d}' auf automatische Hardware-Erkennung zurücksetzen?`],
    [/^Cancel all\s+([\d,.]+)\s+active\/queued download\(s\)\?$/i, (_, n) => `Alle ${n} aktiven/eingereihten Downloads abbrechen?`],
    [/^Full Game Re-Download\s*[—–-]\s*(.+)$/i, (_, g) => `Kompletter Spiel-Download — ${g}`],
    [/^Run REAL system rollback script\s+'(.+)'\?$/i, (_, f) => `ECHTES System-Rollback-Skript '${f}' ausführen?`],
    [/^Run Rollback Script\s*\((.+)\)$/i, (_, f) => `Rollback-Skript ausführen (${f})`],
    [/^Clear\s+(.+)\?$/i, (_, x) => `${translateSubPhrase(x, 'de')} leeren?`],
    [/^(Delete|Remove|Reset|Restore|Rollback|Clear|Save|Close)\s+(.+)$/i, (m, verb, rest) => {
      const v = verb.toLowerCase();
      const obj = translateSubPhrase(rest, 'de');
      if (obj === rest && /\s/.test(rest) && !/^['"`0-9]/.test(rest)) return m;
      if (v === 'delete') return `${obj} löschen`;
      if (v === 'remove') return `${obj} entfernen`;
      if (v === 'reset') return `${obj} zurücksetzen`;
      if (v === 'restore') return `${obj} wiederherstellen`;
      if (v === 'rollback') return `${obj} zurückrollen`;
      if (v === 'clear') return `${obj} leeren`;
      if (v === 'save') return `${obj} speichern`;
      return `${obj} schließen`;
    }],

    // Common Dynamic Toasts (notify)
    [/^Started downloading\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `Download von ${x} gestartet…`],
    [/^Finished downloading\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `Download von ${x} abgeschlossen!`],
    [/^Copied\s+(.+?)\s+to clipboard([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} in die Zwischenablage kopiert${p || '!'}`],
    [/^Copied to clipboard([.!]*)$/i, (_, p) => `In die Zwischenablage kopiert${p || '!'}`],
    [/^Moved\s+'([^']+)'\s+to\s+(.+?)([.!]*)$/i, (_, a, b, p) => `'${a}' nach ${translateSubPhrase(b, 'de')} verschoben${p || '.'}`],
    [/^Moved\s+(.+?)\s+to\s+(.+?)([.!]*)$/i, (_, a, b, p) => `${translateSubPhrase(a, 'de')} nach ${translateSubPhrase(b, 'de')} verschoben${p || '.'}`],
    [/^Added\s+(.+?)\s+to\s+(.+?)([.!]*)$/i, (_, a, b, p) => `${translateSubPhrase(a, 'de')} zu ${translateSubPhrase(b, 'de')} hinzugefügt${p || '.'}`],
    [/^Removed\s+(.+?)\s+from\s+(.+?)([.!]*)$/i, (_, a, b, p) => `${translateSubPhrase(a, 'de')} aus ${translateSubPhrase(b, 'de')} entfernt${p || '.'}`],
    [/^Starting\s+(.+?)\s+installer for\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, s, g) => `Starte ${s}-Installer für ${g}…`],
    [/^Searching Hydra \+ Custom JSON download sources for\s+'(.+?)'(?:…|\.\.\.)?$/i, (_, t) => `Suche Hydra- & JSON-Downloadquellen für '${t}'…`],
    [/^Connecting wireless stream for\s+'(.+?)'\s+to Smart TV(?:…|\.\.\.)?$/i, (_, t) => `Verbinde kabellosen Stream für '${t}' mit Smart-TV…`],
    [/^Fetching live Metacritic Metascore for\s+(.+?)(?:…|\.\.\.)?$/i, (_, t) => `Rufe aktuellen Metacritic-Score für ${t} ab…`],
    [/^Auto-tuning\s+(.+?)\s+for\s+(.+?)(?:…|\.\.\.)?$/i, (_, what, item) => `Optimiere ${translateSubPhrase(what, 'de')} automatisch für ${item}…`],
    [/^Auto-tuning\s*&\s*(playing|launching)\s+(.+?)(?:…|\.\.\.)?$/i, (_, act, item) => `Optimiere & ${act.toLowerCase() === 'playing' ? 'spiele' : 'starte'} ${item}…`],
    [/^Opened\s+(.+)$/i, (_, x) => `${translateSubPhrase(x, 'de')} geöffnet`],
    [/^Back to\s+(.+)$/i, (_, x) => `Zurück zu ${translateSubPhrase(x, 'de')}`],
    [/^Forward to\s+(.+)$/i, (_, x) => `Vorwärts zu ${translateSubPhrase(x, 'de')}`],
    [/^Could not\s+([^:]+):\s*(.+)$/i, (_, act, err) => `Aktion fehlgeschlagen (${translateSubPhrase(act, 'de')}): ${err}`],
    [/^Launch error:\s*(.+)$/i, (_, err) => `Startfehler: ${err}`],
    [/^Saved\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} gespeichert${p || '.'}`],
    [/^Applied\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} angewendet${p || '.'}`],
    [/^Reverted\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} zurückgesetzt${p || '.'}`],
    [/^Updated\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} aktualisiert${p || '.'}`],
    [/^Deleted\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} gelöscht${p || '.'}`],
    [/^Restored\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} wiederhergestellt${p || '.'}`],
    [/^Cleared\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} geleert${p || '.'}`],
    [/^Created\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} erstellt${p || '.'}`],
    [/^Configured\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} konfiguriert${p || '.'}`],
    [/^Uninstalled\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} deinstalliert${p || '.'}`],
    [/^Started\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} gestartet${p || '.'}`],
    [/^Stopped\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} gestoppt${p || '.'}`],
    [/^Queued\s+(.+?)([.!]*)$/i, (_, x, p) => `${translateSubPhrase(x, 'de')} eingereiht${p || '.'}`],
    [/^Scanning\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `Scanne ${translateSubPhrase(x, 'de')}…`],
    [/^Fetching\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `Rufe ${translateSubPhrase(x, 'de')} ab…`],
    [/^Searching\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `Suche ${translateSubPhrase(x, 'de')}…`],
    [/^Starting\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `Starte ${translateSubPhrase(x, 'de')}…`],
    [/^Opening\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `Öffne ${translateSubPhrase(x, 'de')}…`],
    [/^Activating\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `Aktiviere ${translateSubPhrase(x, 'de')}…`],
    [/^Running\s+(.+?)(?:…|\.\.\.|[.!])*$/i, (_, x) => `Führe ${translateSubPhrase(x, 'de')} aus…`]
  ]
};

export function mergeLocaleOverrides(payload) {
  if (!payload || typeof payload !== 'object') return false;
  let changed = false;

  const dictSrc = payload.overrides || payload.dict || payload.locales || payload;
  for (const lang of ['en', 'tr', 'de']) {
    const langBlock = dictSrc?.[lang];
    if (langBlock && typeof langBlock === 'object' && !Array.isArray(langBlock)) {
      for (const [k, v] of Object.entries(langBlock)) {
        if (typeof v === 'string' && v.trim()) {
          if (k.includes('.') || DICT[lang]?.[k] !== undefined) {
            DICT[lang][k] = v;
            changed = true;
          } else if (lang !== 'en') {
            EXACT_PHRASES[lang][k] = v;
            changed = true;
          }
        }
      }
    }
  }

  const phraseSrc = payload.phrases || payload.exactPhrases;
  if (phraseSrc && typeof phraseSrc === 'object') {
    for (const lang of ['tr', 'de']) {
      if (phraseSrc[lang] && typeof phraseSrc[lang] === 'object') {
        for (const [k, v] of Object.entries(phraseSrc[lang])) {
          if (typeof v === 'string' && v.trim()) {
            EXACT_PHRASES[lang][k] = v;
            changed = true;
          }
        }
      }
    }
  }

  if (Array.isArray(payload.terms)) {
    for (const term of payload.terms) {
      const k = term?.key || term?.term || '';
      if (!k) continue;
      for (const lang of ['en', 'tr', 'de']) {
        if (typeof term[lang] === 'string' && term[lang].trim()) {
          if (k.includes('.') || DICT[lang]?.[k] !== undefined) {
            DICT[lang][k] = term[lang];
          } else if (lang !== 'en') {
            EXACT_PHRASES[lang][k] = term[lang];
          }
          changed = true;
        }
      }
    }
  }

  if (changed) invalidatePhraseLookupCache();
  return changed;
}

let overridesFetched = false;
export async function loadRemoteLocaleOverrides(force = false) {
  if (overridesFetched && !force) return;
  overridesFetched = true;
  if (typeof window === 'undefined' || typeof fetch === 'undefined') return;
  try {
    const token = new URLSearchParams(window.location.search).get('token') || '';
    const resp = await fetch('/api/wave5/locales/overrides', {
      headers: token ? { 'X-UCC-Token': token } : {}
    });
    if (!resp.ok) return;
    const data = await resp.json();
    if (mergeLocaleOverrides(data) && (uiLang.value || 'en') !== 'en') {
      sweepDomTranslations();
    }
  } catch {}
}

export function t(key, fallback = '') {
  const lang = uiLang.value || 'en';
  return DICT[lang]?.[key] ?? DICT.en?.[key] ?? fallback ?? key;
}

function canonicalizePhraseKey(str) {
  return String(str || '')
    .replace(/\s+/g, ' ')
    .trim()
    .replace(/[’‘`]/g, "'")
    .replace(/[“”]/g, '"')
    .replace(/…/g, '...')
    .replace(/\s*[—–]\s*/g, ' - ');
}

function getPhraseLookupCache(lang) {
  if (lang !== 'tr' && lang !== 'de') return null;
  if (_phraseLookupCache[lang]) return _phraseLookupCache[lang];

  const normExact = new Map();
  const normLower = new Map();
  const knownEnLower = new Set();
  const reverseToEn = new Map();

  const registerPair = (enStr, locStr) => {
    if (!enStr || !locStr || typeof enStr !== 'string' || typeof locStr !== 'string') return;
    const canonEn = canonicalizePhraseKey(enStr);
    if (!canonEn) return;
    const lowerEn = canonEn.toLowerCase();
    normExact.set(canonEn, locStr);
    normLower.set(lowerEn, locStr);
    if (locStr !== enStr) {
      knownEnLower.add(lowerEn);
      const canonLocLower = canonicalizePhraseKey(locStr).toLowerCase();
      if (canonLocLower && !reverseToEn.has(canonLocLower)) {
        reverseToEn.set(canonLocLower, enStr);
      }
    }
  };

  if (EXTENDED_PHRASES?.[lang]) {
    for (const [k, v] of Object.entries(EXTENDED_PHRASES[lang])) {
      registerPair(k, v);
    }
  }
  if (DICT.en && DICT[lang]) {
    for (const [k, enVal] of Object.entries(DICT.en)) {
      const locVal = DICT[lang][k];
      if (enVal && locVal) registerPair(enVal, locVal);
    }
  }
  if (EXACT_PHRASES[lang]) {
    for (const [k, v] of Object.entries(EXACT_PHRASES[lang])) {
      registerPair(k, v);
    }
  }

  const built = { normExact, normLower, knownEnLower, reverseToEn };
  _phraseLookupCache[lang] = built;
  return built;
}

function lookupExact(str, lang) {
  if (!str || lang === 'en') return null;
  const direct = EXACT_PHRASES[lang]?.[str] || EXTENDED_PHRASES?.[lang]?.[str];
  if (direct) return direct;

  const compact = str.replace(/\s+/g, ' ').trim();
  if (!compact) return null;
  if (compact !== str) {
    const compactHit = EXACT_PHRASES[lang]?.[compact] || EXTENDED_PHRASES?.[lang]?.[compact];
    if (compactHit) return compactHit;
  }

  const cache = getPhraseLookupCache(lang);
  if (!cache) return null;

  const canon = canonicalizePhraseKey(compact);
  const normHit = cache.normExact.get(canon);
  if (normHit) return normHit;

  if (/[A-Za-z]/.test(canon)) {
    const lowerHit = cache.normLower.get(canon.toLowerCase());
    if (lowerHit) return lowerHit;
  }
  return null;
}

function reverseTranslateToEnglishIfLocalized(str, lang) {
  if (!str || lang === 'en') return str;
  const trimmed = str.replace(/\s+/g, ' ').trim();
  if (!trimmed) return str;
  const cache = getPhraseLookupCache(lang);
  if (!cache) return str;
  const canonLower = canonicalizePhraseKey(trimmed).toLowerCase();
  if (cache.knownEnLower.has(canonLower)) return str;
  const enHit = cache.reverseToEn.get(canonLower);
  return enHit || str;
}

const LEAD_DECOR_RE = /^((?:[✓✔★☆♥♡✦✧▶►▸▾▴◀◄⬇⬆↻↺✕✖×+•·|—–\-→←⚡🔒🔓♪♫⚠∞]+\s*)+)/u;
const TRAIL_DECOR_RE = /((\s*(?:\(\d[\d,./%\s]*\)|\[\d[\d,./%\s]*\]|\(\d+\s+[A-Za-z]+\)|[✓✔★☆♥♡✦✧▶►▸▾:…!?.→←•·♪♫]+))+)$/u;
const COMPOUND_SEP_RE = /(\s+(?:•|·|\||—|–|→|\/)\s+)/;
const URL_SCHEME_RE = /^(https?|ftp|magnet|steam|file|mailto|ws|wss|ucc-cloud)$/i;

function translateCorePhrase(str, lang, depth = 0) {
  if (!str || depth > 5 || !/[A-Za-z]/.test(str)) return str;

  // 1. Direct, whitespace-normalized, punctuation-normalized, or case-insensitive exact hit
  const exact = lookupExact(str, lang);
  if (exact) return exact;

  const hasMultiLineBreak = /\r?\n/.test(str);
  const compact = str.replace(/\s+/g, ' ').trim();

  // 2. Dynamic pattern rules (check specific EXTENDED_PATTERNS before generic verb catch-all PATTERN_RULES)
  if (!/\r?\n\s*\r?\n/.test(str)) {
    const extRules = EXTENDED_PATTERNS?.[lang] || [];
    for (const [rx, replacer] of extRules) {
      const m = compact.match(rx);
      if (m) {
        const translatedArgs = m.slice(1).map((cap) =>
          (typeof cap === 'string' && /[A-Za-z]{2,}/.test(cap))
            ? translateCorePhrase(cap.trim(), lang, depth + 1)
            : cap
        );
        return replacer(m[0], ...translatedArgs);
      }
    }

    const rules = PATTERN_RULES[lang] || [];
    for (const [rx, replacer] of rules) {
      const m = compact.match(rx);
      if (m) return replacer(...m);
    }
  }

  // 3. Multi-line / multi-paragraph recursive translation preserving exact line breaks
  if (hasMultiLineBreak) {
    const lineTokens = str.split(/(\r?\n+)/);
    if (lineTokens.length >= 3) {
      let anyLineChanged = false;
      const outLines = lineTokens.map((tok, idx) => {
        if (idx % 2 === 1 || !tok.trim()) return tok;
        const tLine = translateCorePhrase(tok.trim(), lang, depth + 1);
        if (tLine !== tok.trim()) {
          anyLineChanged = true;
          const lead = tok.slice(0, tok.indexOf(tok.trim()));
          const trail = tok.slice(tok.indexOf(tok.trim()) + tok.trim().length);
          return `${lead}${tLine}${trail}`;
        }
        return tok;
      });
      if (anyLineChanged) return outLines.join('');
    }
  }

  // 4. Decorative prefix/suffix & count-badge peeling
  const leadMatch = compact.match(LEAD_DECOR_RE);
  const afterLead = leadMatch ? compact.slice(leadMatch[0].length) : compact;
  const trailMatch = afterLead.match(TRAIL_DECOR_RE);
  if (leadMatch || trailMatch) {
    const leadTok = leadMatch ? leadMatch[0] : '';
    const trailTok = trailMatch ? trailMatch[0] : '';
    const inner = trailMatch ? afterLead.slice(0, afterLead.length - trailTok.length) : afterLead;
    if (inner && inner !== compact && /[A-Za-z]/.test(inner)) {
      const innerOut = translateCorePhrase(inner, lang, depth + 1);
      const trailOut = trailTok.replace(/\((\d+\s+[A-Za-z]+)\)/g, (full, p1) => {
        const tp = translateCorePhrase(p1, lang, depth + 1);
        return tp !== p1 ? `(${tp})` : full;
      });
      if (innerOut !== inner || trailOut !== trailTok) {
        return `${leadTok}${innerOut}${trailOut}`;
      }
    }
  }

  // 5. Compound separator splitting (" • ", " · ", " | ", " — ", " – ", " → ", " / ")
  const segParts = compact.split(COMPOUND_SEP_RE);
  if (segParts.length >= 3) {
    let anySegChanged = false;
    for (let i = 0; i < segParts.length; i += 2) {
      const seg = segParts[i];
      if (!seg || !/[A-Za-z]/.test(seg)) continue;
      const tSeg = translateCorePhrase(seg.trim(), lang, depth + 1);
      if (tSeg !== seg.trim()) {
        segParts[i] = tSeg;
        anySegChanged = true;
      }
    }
    if (anySegChanged) return segParts.join('');
  }

  // 6. Compositional "Label: Value" translation
  const kv = compact.match(/^([^:]{2,48}):(\s+)(.+)$/);
  if (kv) {
    const rawLabel = kv[1].trim();
    const sepWs = kv[2];
    const rawVal = kv[3].trim();
    if (!URL_SCHEME_RE.test(rawLabel) && !/^\d+$/.test(rawLabel)) {
      let leftOut = translateCorePhrase(rawLabel, lang, depth + 1);
      if (leftOut === rawLabel) {
        const withColon = lookupExact(`${rawLabel}:`, lang);
        if (withColon) leftOut = withColon.replace(/:\s*$/, '');
      }
      const rightOut = translateCorePhrase(rawVal, lang, depth + 1);
      if (leftOut !== rawLabel || rightOut !== rawVal) {
        return `${leftOut}:${sepWs}${rightOut}`;
      }
    }
  }

  // 7. Trailing parenthetical composition (e.g. "Setting hint (Currently ON — click to turn OFF.)")
  const parenMatch = compact.match(/^(.+?)\s+\(([^()]+)\)([.?!]*)$/);
  if (parenMatch) {
    const basePart = parenMatch[1].trim();
    const parenInner = parenMatch[2].trim();
    const endPunct = parenMatch[3] || '';
    const baseOut = translateCorePhrase(basePart, lang, depth + 1);
    const parenOut = translateCorePhrase(parenInner, lang, depth + 1);
    if (baseOut !== basePart || parenOut !== parenInner) {
      return `${baseOut} (${parenOut})${endPunct}`;
    }
  }

  // 8. Multi-sentence prose composition
  const sentTokens = compact.split(/([.?!])(\s+)(?=[A-Z0-9"'“(✓★✦])/);
  if (sentTokens.length >= 4) {
    let anySentChanged = false;
    const rebuilt = [];
    for (let i = 0; i < sentTokens.length; i += 3) {
      const body = sentTokens[i] || '';
      const punct = sentTokens[i + 1] || '';
      const ws = sentTokens[i + 2] || '';
      const fullSent = `${body}${punct}`.trim();
      if (fullSent && /[A-Za-z]/.test(fullSent)) {
        const tSent = translateCorePhrase(fullSent, lang, depth + 1);
        if (tSent !== fullSent) anySentChanged = true;
        rebuilt.push(tSent + ws);
      } else {
        rebuilt.push(body + punct + ws);
      }
    }
    if (anySentChanged) return rebuilt.join('');
  }

  return str;
}

export function translatePhrase(rawText, langOverride = null) {
  const lang = langOverride || uiLang.value || 'en';
  if (lang === 'en' || !rawText || typeof rawText !== 'string') return rawText;
  if (!EXTENDED_PHRASES[lang]) ensureExtendedCatalogLoaded(lang);
  const trimmed = rawText.trim();
  if (!trimmed || trimmed.length > 3200) return rawText;
  if (!/[A-Za-z]/.test(trimmed)) return rawText;

  const startIdx = rawText.indexOf(trimmed);
  const leadWs = startIdx > 0 ? rawText.slice(0, startIdx) : '';
  const trailWs = rawText.slice(startIdx + trimmed.length);
  const translated = translateCorePhrase(trimmed, lang, 0);
  if (!translated || translated === trimmed) return rawText;
  return `${leadWs}${translated}${trailWs}`;
}

export function setUiLanguage(code) {
  if (!['en', 'tr', 'de'].includes(code)) return;
  if (code !== 'en') ensureExtendedCatalogLoaded(code);
  try {
    localStorage.setItem('ucc_vp_app_uiLang', JSON.stringify(code));
  } catch {}
  uiLang.value = code;
  if (typeof document !== 'undefined') {
    document.documentElement.lang = code;
  }
}

export function cycleUiLanguage() {
  const order = ['en', 'tr', 'de'];
  const next = order[(order.indexOf(uiLang.value || 'en') + 1) % order.length];
  setUiLanguage(next);
  return next;
}

export const currentLangMeta = computed(() =>
  SUPPORTED_UI_LANGS.find(l => l.code === uiLang.value) || SUPPORTED_UI_LANGS[0]
);

// Lossless WeakMap-backed DOM phrase & attribute translator for dynamic child components
const originalTextMap = new WeakMap();
const lastTranslatedMap = new WeakMap();
const originalAttrMap = new WeakMap();
const lastAttrMap = new WeakMap();
const TRANSLATABLE_ATTRS = ['placeholder', 'title', 'aria-label'];
let domObserver = null;
let domTimer = null;

export function getOriginalNodeEnglishText(el) {
  if (!el) return '';
  const lang = uiLang.value || 'en';
  if (el.nodeType === 3) {
    const base = originalTextMap.get(el) ?? el.nodeValue ?? '';
    return lang === 'en' ? base : reverseTranslateToEnglishIfLocalized(base, lang);
  }
  if (typeof document === 'undefined' || !document.createTreeWalker) {
    const fallback = el.textContent || '';
    return lang === 'en' ? fallback : reverseTranslateToEnglishIfLocalized(fallback, lang);
  }
  const parts = [];
  const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT);
  let node;
  while ((node = walker.nextNode())) {
    if (node.parentElement?.tagName === 'SVG' || node.parentElement?.closest?.('svg')) continue;
    const orig = originalTextMap.get(node);
    parts.push(orig !== undefined ? orig : (node.nodeValue || ''));
  }
  const joined = parts.length ? parts.join('') : (el.textContent || '');
  return lang === 'en' ? joined : reverseTranslateToEnglishIfLocalized(joined, lang);
}

export function getOriginalElementAttr(el, attr) {
  if (!el || !attr || typeof el.getAttribute !== 'function') return '';
  const saved = originalAttrMap.get(el)?.[attr];
  if (saved !== undefined) {
    const lang = uiLang.value || 'en';
    return lang === 'en' ? saved : reverseTranslateToEnglishIfLocalized(saved, lang);
  }
  if (attr === 'title' && el.hasAttribute?.('data-ucc-orig-title')) {
    const stashed = el.getAttribute('data-ucc-orig-title') ?? '';
    const lang = uiLang.value || 'en';
    return lang === 'en' ? stashed : reverseTranslateToEnglishIfLocalized(stashed, lang);
  }
  const raw = el.getAttribute(attr) ?? '';
  const lang = uiLang.value || 'en';
  return lang === 'en' ? raw : reverseTranslateToEnglishIfLocalized(raw, lang);
}

function shouldSkipElement(el) {
  if (!el || !el.tagName) return true;
  const tag = el.tagName;
  return tag === 'SCRIPT' || tag === 'STYLE' || tag === 'CODE' || tag === 'PRE' || tag === 'TEXTAREA' || tag === 'SVG';
}

function translateSingleElementAttr(el, attr, origObj, lastObj, lang) {
  const curAttr = el.getAttribute(attr);
  if (!curAttr || !curAttr.trim()) return;
  if (lastObj[attr] !== undefined && curAttr !== lastObj[attr]) {
    origObj[attr] = curAttr;
  } else if (origObj[attr] === undefined) {
    origObj[attr] = curAttr;
  }
  const baseAttr = origObj[attr] || curAttr;
  const nextAttr = lang === 'en' ? baseAttr : translatePhrase(baseAttr, lang);
  if (nextAttr !== curAttr) {
    el.setAttribute(attr, nextAttr);
  }
  lastObj[attr] = nextAttr;
}

function sweepDomTranslations() {
  if (typeof document === 'undefined') return;
  const root = document.getElementById('app');
  if (!root) return;
  const lang = uiLang.value || 'en';

  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  let node;
  while ((node = walker.nextNode())) {
    const parent = node.parentElement;
    if (!parent || shouldSkipElement(parent) || parent.closest?.('code, pre, svg, [data-no-i18n]')) continue;

    const cur = node.nodeValue || '';
    if (!cur.trim()) continue;

    // If Vue reactive rendering updated the text node independently since our last translation, refresh baseline!
    const prevOut = lastTranslatedMap.get(node);
    if (prevOut !== undefined && cur !== prevOut) {
      originalTextMap.set(node, cur);
    } else if (!originalTextMap.has(node)) {
      originalTextMap.set(node, cur);
    }

    const baseEn = originalTextMap.get(node) || cur;
    const nextVal = lang === 'en' ? baseEn : translatePhrase(baseEn, lang);
    if (nextVal !== cur) {
      node.nodeValue = nextVal;
    }
    lastTranslatedMap.set(node, nextVal);
  }

  // Also translate & losslessly restore placeholder, title, aria-label, <option label>, and <input type="button|submit|reset" value>
  const attrEls = root.querySelectorAll(
    '[placeholder], [title], [data-ucc-orig-title], [aria-label], option[label], input[type="button"][value], input[type="submit"][value], input[type="reset"][value]'
  );
  for (const el of attrEls) {
    if (el.closest?.('[data-no-i18n]')) continue;
    let origObj = originalAttrMap.get(el);
    let lastObj = lastAttrMap.get(el);
    if (!origObj) { origObj = {}; originalAttrMap.set(el, origObj); }
    if (!lastObj) { lastObj = {}; lastAttrMap.set(el, lastObj); }

    for (const attr of TRANSLATABLE_ATTRS) {
      translateSingleElementAttr(el, attr, origObj, lastObj, lang);
    }
    if (el.hasAttribute('data-ucc-orig-title') && !el.hasAttribute('title')) {
      const stashed = el.getAttribute('data-ucc-orig-title') || '';
      if (origObj.title === undefined && stashed.trim()) {
        origObj.title = stashed;
      }
      if (origObj.title) {
        const nextStashed = lang === 'en' ? origObj.title : translatePhrase(origObj.title, lang);
        if (nextStashed !== stashed) el.setAttribute('data-ucc-orig-title', nextStashed);
        lastObj.title = nextStashed;
      }
    }
    if (el.tagName === 'OPTION' && el.hasAttribute('label')) {
      translateSingleElementAttr(el, 'label', origObj, lastObj, lang);
    }
    if (el.tagName === 'INPUT' && /^(button|submit|reset)$/i.test(el.type || '') && el.hasAttribute('value')) {
      translateSingleElementAttr(el, 'value', origObj, lastObj, lang);
    }
  }
}

export function startDomI18nEngine() {
  document.documentElement.lang = uiLang.value || 'en';
  loadRemoteLocaleOverrides(false);

  const scheduleSweep = () => {
    if (domTimer) clearTimeout(domTimer);
    domTimer = setTimeout(sweepDomTranslations, 35);
  };

  watch(uiLang, (newLang) => {
    const active = newLang || 'en';
    document.documentElement.lang = active;
    if (active !== 'en') ensureExtendedCatalogLoaded(active);
    sweepDomTranslations();
  });

  if (!domObserver && typeof MutationObserver !== 'undefined') {
    const root = document.getElementById('app') || document.body;
    domObserver = new MutationObserver(() => {
      if ((uiLang.value || 'en') !== 'en') scheduleSweep();
    });
    domObserver.observe(root, { childList: true, subtree: true });
  }

  if ((uiLang.value || 'en') !== 'en') {
    ensureExtendedCatalogLoaded(uiLang.value);
    scheduleSweep();
  }
}
