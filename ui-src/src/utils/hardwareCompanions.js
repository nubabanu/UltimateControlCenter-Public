// A CPU-Z text export may contain serial numbers, a PC name, and paths.
// Parse only the fields used for comparison in this browser. Never upload the file.
export function cpuZSummary(text) {
  if(typeof text !== 'string'||text.length>4194304||!/^CPU-Z\s+(?:TXT\s+)?Report\b/im.test(text))return null;
  const frequency=/^Memory Frequency[ \t]+(\d{2,5}(?:[.,]\d{1,3})?)[ \t]*MHz\b/im.exec(text);
  const type=/^Memory Type[ \t]+((?:LP)?DDR[2-6]X?)\b/im.exec(text);
  if(!frequency||!type)return null;
  const clock=Number(frequency[1].replace(',','.'));
  if(!Number.isFinite(clock)||clock<50||clock>16000)return null;
  const latency=/^CAS# latency \(CL\)[ \t]+(\d{1,3}(?:[.,]\d+)?)/im.exec(text);
  const profiles=new Set();
  for(const match of text.matchAll(/^[ \t]*(XMP|EXPO) profile[ \t]+((?:XMP|EXPO)-\d{3,5})\b/gim)) {
    if(profiles.size>=12)break;
    profiles.add(match[2].toUpperCase());
  }
  return {type:type[1].toUpperCase(),clock,rate:Math.round(clock*2),cas:latency?Number(latency[1].replace(',','.')):null,profiles:[...profiles]};
}

const outcomes=['unknown','pass','fail','uncertain'];
const occtTests=['memory','cpu','gpu','vram','combined'];
export function resultRecord(src,kind,model) {
  if(!src||!model||src.model!==model||src.kind!==kind||!Number.isFinite(src.at)||src.at<=0||
     src.at>Date.now()+60000)return null;
  const record={kind,model,at:src.at};
  if(kind==='trixx'&&Array.isArray(src.fans)&&src.fans.length===3&&
     src.fans.every(x=>outcomes.includes(x))&&src.fans.some(x=>x!=='unknown')) {
    return {...record,fans:[...src.fans]};
  }
  if(kind==='occt'&&occtTests.includes(src.test)&&Number.isInteger(src.minutes)&&src.minutes>=1&&
     src.minutes<=1440&&outcomes.slice(1).includes(src.result)) {
    return {...record,test:src.test,minutes:src.minutes,result:src.result};
  }
  return null;
}

export function evidenceLabel(item) {
  if(item.signal)return 'signal';
  if(item.files.some(f=>f.running&&f.trusted))return 'running';
  if(item.processSeen)return 'process';
  if(item.files.some(f=>f.trusted))return 'verified';
  return item.files.length?'unverified':'missing';
}

export function selectedBinary(item,selection) {
  const preferred=selection?.[item.id];
  if(preferred)return item.files.find(f=>f.key===preferred&&f.trusted)||null;
  const valid=item.files.filter(f=>f.trusted);
  return valid.length===1?valid[0]:null;
}

// Do not merge the fan records or primary sensor stream of identical cards.
export function distinctSapphire(boards) {
  return boards.filter(b=>b.sapphire && b.model && boards.filter(x=>x.model===b.model).length===1);
}
export function matchingSensors(snapshot,model) {
  const name=snapshot?.reading?.primaryGpuName;
  if(!name||!model||!Array.isArray(snapshot.boards))return null;
  const same=snapshot.boards.filter(b=>b.name===name);
  if(same.length!==1||!same[0].sapphire||same[0].model!==model)return null;
  return distinctSapphire(snapshot.boards).includes(same[0])?snapshot.reading:null;
}
let focusUntil=0;
export function requestRecorderFocus() {focusUntil=Date.now()+30000;}
export function focusRecorderIfRequested(element) {
  if(!element||Date.now()>focusUntil)return;
  focusUntil=0;
  requestAnimationFrame(()=>{
    if(!element.isConnected)return;
    element.scrollIntoView({block:'center'});
    element.focus({preventScroll:true});
  });
}

export const hardwareText={
  title:['Hardware companions','Hardware-Begleiter','Donanım yardımcıları'],
  optional:['Optional · separate from Install All','Optional · von „Alle installieren“ ausgenommen','İsteğe bağlı · Tümünü kur seçeneğine dahil değil'],
  openPanel:['Check this PC','Diesen PC prüfen','Bu bilgisayarı denetle'],
  read:['Checking local files and publishers…','Lokale Dateien und Herausgeber werden geprüft…','Yerel dosyalar ve yayıncılar denetleniyor…'],
  refresh:['Check again','Erneut prüfen','Yeniden denetle'],
  observed:['Last check','Letzte Prüfung','Son kontrol'],
  other:['Different graphics hardware','Andere Grafikhardware','Farklı grafik donanımı'],
  general:['Works across vendors','Herstellerübergreifend','Farklı markaları destekler'],
  unknown:['Unconfirmed','Unbestätigt','Doğrulanmadı'],
  radeon:['Radeon detected','Radeon erkannt','Radeon algılandı'],
  'check-model':['Sapphire detected · confirm model','Sapphire erkannt · Modell prüfen','Sapphire algılandı · modeli doğrulayın'],
  signal:['Frames at last check','Bilddaten bei letzter Prüfung','Son kontrolde kareler alındı'],
  running:['Matching process','Prozess bestätigt','İşlem eşleşti'],
  verified:['Publisher verified','Herausgeber bestätigt','Yayıncı doğrulandı'],
  process:['Process name only','Nur Prozessname','Yalnızca işlem adı'],
  unverified:['Publisher unverified','Herausgeber nicht bestätigt','Yayıncı doğrulanmadı'],
  missing:['No file found','Keine Datei gefunden','Dosya bulunamadı'],
  open:['Open app','App öffnen','Uygulamayı aç'],
  vendor:['Official site','Herstellerseite','Resmi sayfa'],
  file:['File version','Dateiversion','Dosya sürümü'],
  choose:['Choose a verified copy','Geprüfte Kopie auswählen','Doğrulanmış kopyayı seç'],
  options:['Show other hardware','Andere Hardware anzeigen','Diğer donanımları göster'],
  evidence:['Files and publishers','Dateien und Herausgeber','Dosyalar ve yayıncılar'],
  trixx:['On supported NITRO+ models, open Fan Health and run its check. One RPM signal cannot verify three fans.',
    'Bei unterstützten NITRO+ Modellen Fan Health öffnen und prüfen. Ein Drehzahlsignal bestätigt nicht alle drei Lüfter.',
    'Desteklenen NITRO+ modellerinde Fan Health testini çalıştırın. Tek devir değeri üç fanı doğrulayamaz.'],
  adrenalin:['Compare the driver’s active limits with UCC. A full AMD installation may be needed for tuning.',
    'Aktive Treibergrenzen mit UCC vergleichen. Für Tuning kann die AMD-Vollinstallation nötig sein.',
    'Etkin sürücü sınırlarını UCC ile karşılaştırın. Ayar değişiklikleri tam AMD kurulumu gerektirebilir.'],
  cpuz:['Check the Memory and SPD tabs. Read a text report locally to compare its measured clock with its listed profiles.',
    'Memory und SPD prüfen. Einen Textbericht lokal einlesen und Takt mit Profilen vergleichen.',
    'Memory ve SPD sekmelerini denetleyin. Ölçülen saat hızı ile profilleri karşılaştırmak için metin raporunu yerel olarak okuyun.'],
  occt:['Opens OCCT without starting a test. Review temperatures and recent incidents first. Keep GPU tests off if cooling is unresolved.',
    'Öffnet OCCT ohne Teststart. Erst Temperaturen und Vorfälle prüfen. Bei Kühlproblemen keine GPU-Tests ausführen.',
    'OCCT test başlatmadan açılır. Önce sıcaklıkları ve olayları kontrol edin. Soğutma sorunu çözülmeden GPU testi yapmayın.'],
  presentmon:['UCC can capture frame times when RTSS is unavailable. The command-line tool only runs through the configured recorder.',
    'UCC kann Frametimes erfassen, wenn RTSS fehlt. Das Kommandozeilentool wird über die Aufzeichnung genutzt.',
    'RTSS yoksa UCC kare sürelerini ölçebilir. Komut satırı aracı yapılandırılmış kayıt üzerinden kullanılır.'],
  fallback:['PresentMon fallback','PresentMon-Ersatzmessung','Yedek PresentMon ölçümü'],
  on:['On','Ein','Açık'],off:['Off','Aus','Kapalı'],
  live:['Live monitor','Live-Monitor','Canlı izleme'],
  overlays:['Frame recording settings','Aufnahmeeinstellungen','Kare kaydı ayarları'],
  firmware:['Firmware and RAM checks','Firmware und RAM prüfen','Ürün yazılımı ve RAM denetimi'],
  tuning:['PC health and tuning','PC-Zustand und Tuning','Bilgisayar sağlığı ve ayarlar'],
  fan:['Fan','Lüfter','Fan'],model:['Board model','Kartenmodell','Kart modeli'],
  manual:['Your observation · stored in this UCC browser only','Eigene Beobachtung · nur in diesem UCC-Browser gespeichert','Kendi gözleminiz · yalnızca bu UCC tarayıcısında saklanır'],
  limit:['Manual records never clear a cooling alert or certify stability.','Eigene Angaben löschen keine Kühlwarnung und bestätigen keine Stabilität.','Elle girilen kayıtlar soğutma uyarılarını kaldırmaz ve kararlılığı kanıtlamaz.'],
  manualTitle:['Record a result','Ergebnis eintragen','Sonucu kaydet'],
  save:['Save observation','Beobachtung speichern','Gözlemi kaydet'],
  saved:['Recorded','Eingetragen','Kaydedildi'], clear:['Clear record','Eintrag entfernen','Kaydı sil'],
  undo:['Undo','Rückgängig','Geri al'],pass:['Pass','Bestanden','Geçti'],fail:['Fail','Fehler','Başarısız'],uncertain:['Unclear','Unklar','Belirsiz'],
  failedFan:['Fan fault recorded. Stop heavy workloads and check the card with Sapphire support.',
    'Lüfterfehler gemeldet. Hohe Last beenden und die Karte mit Sapphire prüfen.',
    'Fan hatası kaydedildi. Ağır yükleri durdurun ve Sapphire desteğiyle kartı kontrol edin.'],
  test:['Test','Test','Test'], minutes:['Minutes','Minuten','Dakika'],outcome:['Outcome','Ergebnis','Sonuç'],
  combined:['Combined','Kombiniert','Birleşik'],memory:['Memory','Speicher','Bellek'],cpu:['CPU','CPU','CPU'],gpu:['GPU','GPU','GPU'],vram:['VRAM','VRAM','VRAM'],
  report:['Read CPU-Z TXT report','CPU-Z-TXT-Bericht lesen','CPU-Z TXT raporu oku'],
  badFile:['Choose a CPU-Z text report with memory readings up to 4 MiB.','CPU-Z-Textbericht mit Speicherwerten bis 4 MiB auswählen.','Bellek değerleri olan en fazla 4 MiB CPU-Z metin raporu seçin.'],
  history:['File date · historical data','Dateidatum · historische Daten','Dosya tarihi · geçmiş veriler'],
  spd:['Listed profiles · active profile unknown','Aufgeführte Profile · aktives Profil unbekannt','Listelenen profiller · etkin profil bilinmiyor'],
  verify:['Windows may ask for approval. Opening an app never starts a UCC test.','Windows kann um Zustimmung bitten. Das Öffnen startet keinen UCC-Test.','Windows onay isteyebilir. Uygulama açıldığında UCC testi başlatılmaz.'],
  restricted:['Fan notes require a uniquely identified Sapphire model. Check the physical board in TriXX.','Für Lüftereinträge muss das Sapphire-Modell eindeutig sein. Karte in TriXX prüfen.','Fan kayıtları için Sapphire modeli benzersiz olmalıdır. Kartı TriXX içinde kontrol edin.'],
  retry:['Check could not finish. Try again.','Prüfung nicht abgeschlossen. Erneut versuchen.','Denetim tamamlanamadı. Yeniden deneyin.'],
  storage:['Could not save this observation locally.','Lokales Speichern fehlgeschlagen.','Gözlem yerel olarak kaydedilemedi.'],
  matches:['Verified files','Geprüfte Dateien','Doğrulanmış dosyalar'],
  hidden:['Other hardware','Andere Hardware','Diğer donanım']
};
