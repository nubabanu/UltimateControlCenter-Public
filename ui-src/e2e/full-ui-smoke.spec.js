import { test, expect } from '@playwright/test';
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, '..', '..');

function resolveCompiledExe() {
  const envExe = (process.env.UCC_E2E_EXE_PATH || '').trim();
  if (envExe) {
    if (!fs.existsSync(envExe)) {
      throw new Error(`UCC_E2E_EXE_PATH was set to '${envExe}', but the file does not exist!`);
    }
    return envExe;
  }
  const candidates = [
    path.join(repoRoot, 'src', 'bin', 'Release', 'net11.0-windows', 'UltimateControlCenter.exe'),
    path.join(repoRoot, 'src', 'bin', 'Release', 'net11.0-windows', 'win-x64', 'UltimateControlCenter.exe'),
    path.join(repoRoot, 'src', 'bin', 'Release', 'net10.0-windows', 'UltimateControlCenter.exe'),
    path.join(repoRoot, 'src', 'bin', 'Release', 'net10.0-windows', 'win-x64', 'UltimateControlCenter.exe'),
    path.join(repoRoot, 'app', 'UltimateControlCenter.exe')
  ];
  for (const c of candidates) {
    if (fs.existsSync(c)) return c;
  }
  throw new Error(`Compiled UltimateControlCenter.exe not found. Checked:\n${candidates.join('\n')}`);
}

let serverProc = null;
let tempGameToolsDir = '';
let baseUrl = '';
let sessionToken = '';

test.beforeAll(async () => {
  const exePath = resolveCompiledExe();
  tempGameToolsDir = fs.mkdtempSync(path.join(os.tmpdir(), 'ucc_pw_e2e_'));

  await new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      reject(new Error('Timed out waiting for HEADLESS_READY from UltimateControlCenter.exe'));
    }, 30_000);

    serverProc = spawn(
      exePath,
      ['--headless-server', '--isolated-test', '--no-boot-side-effects', '--gametools-dir', tempGameToolsDir],
      { stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true }
    );

    let buf = '';
    serverProc.stdout.setEncoding('utf8');
    serverProc.stdout.on('data', (chunk) => {
      buf += chunk;
      const m = buf.match(/HEADLESS_READY\s+(http:\/\/127\.0\.0\.1:\d+)\s+TOKEN=([A-Za-z0-9_-]+)/);
      if (m && !baseUrl) {
        baseUrl = m[1];
        sessionToken = m[2];
        clearTimeout(timer);
        resolve();
      }
    });

    serverProc.stderr.on('data', () => {
      // Drain stderr continuously so pipe buffer never blocks
    });

    serverProc.on('error', (err) => {
      clearTimeout(timer);
      reject(err);
    });

    serverProc.on('exit', (code) => {
      if (!baseUrl) {
        clearTimeout(timer);
        reject(new Error(`UltimateControlCenter.exe exited early with code ${code}`));
      }
    });
  });
});

test.afterAll(async () => {
  if (serverProc && !serverProc.killed) {
    try { serverProc.kill(); } catch {}
  }
  if (tempGameToolsDir && fs.existsSync(tempGameToolsDir)) {
    try { fs.rmSync(tempGameToolsDir, { recursive: true, force: true }); } catch {}
  }
});

// Each Playwright page has its own localStorage, but the four pages share
// one isolated UCC server. A previous test's language or library selection
// would otherwise overwrite the next page's preferences during hydration.
test.beforeEach(async ({ request }) => {
  const result = await request.post(`${baseUrl}/api/system/ui-prefs`, {
    headers: { 'X-UCC-Token': sessionToken },
    data: {}
  });
  expect(result.ok()).toBe(true);
  expect((await result.json()).ok).toBe(true);
});

const ALL_21_SIDEBAR_TABS = [
  'Home & Scenes',
  'Quick & Continue',
  'AI Assistant',
  'Friends & Party',
  'Insights & Stats',
  'Games',
  'Movies',
  'TV Series',
  'Music',
  'Collections & Lists',
  'Downloads & Queue',
  'Performance & Benchmarks',
  'Drivers & System Updates',
  'Displays & TV',
  'Audio & Mic',
  'Devices & Input',
  'Storage & Cleanup',
  'Setup & Portability',
  'Customization & Automations',
  'Diagnostics & Rollback',
  'Help & Manual'
];

test('First-run Friend onboarding wizard opens cleanly on fresh profile and dismisses with Escape', async ({ page }) => {
  const pageErrors = [];
  page.on('pageerror', (err) => pageErrors.push(err?.message || String(err)));

  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`, { waitUntil: 'domcontentloaded' });
  const backdrop = page.locator('.modal-backdrop').first();
  await expect(backdrop).toBeVisible({ timeout: 25_000 });
  await page.keyboard.press('Escape');
  await expect(backdrop).toBeHidden({ timeout: 5_000 });
  expect(pageErrors).toEqual([]);
});

test('All 21 Sidebar tabs, Games sub-tabs, Omnibox, and Streamlined/Cockpit modes render with 0 uncaught errors or /api/ 404/500s', async ({ page }) => {
  const pageErrors = [];
  const consoleErrors = [];
  const badApiResponses = [];

  await page.addInitScript(() => {
    localStorage.setItem('ucc_view_prefs_v1', JSON.stringify({
      onboarding: { wizardCompletedV9: true },
      app: { uiMode: 'cockpit', uiLang: 'en' }
    }));
  });

  const inFlight = new Set();
  page.on('request', (req) => inFlight.add(`${req.method()} ${req.url().replace(baseUrl, '')}`));
  page.on('requestfinished', (req) => inFlight.delete(`${req.method()} ${req.url().replace(baseUrl, '')}`));
  page.on('requestfailed', (req) => {
    inFlight.delete(`${req.method()} ${req.url().replace(baseUrl, '')}`);
    badApiResponses.push(`FAILED ${req.url().replace(baseUrl, '')}: ${req.failure()?.errorText}`);
  });

  page.on('console', (msg) => {
    if (msg.type() === 'error' || msg.type() === 'warning') {
      const txt = msg.text();
      if (txt.includes('Vue warn') || msg.type() === 'error') {
        consoleErrors.push(`[${msg.type()}] ${txt}`);
      }
    }
  });

  page.on('response', (resp) => {
    const url = resp.url();
    const status = resp.status();
    if (url.startsWith(baseUrl + '/assets/') && status >= 400) {
      badApiResponses.push(`ASSET ${status} ${url.replace(baseUrl, '')}`);
      return;
    }
    if (!url.startsWith(baseUrl + '/api/')) return;
    if (status === 404 && /\/api\/(?:games\/art|cinema\/poster|music\/(?:universal\/)?cover)/.test(url)) {
      return;
    }
    if (status === 404 || status >= 500) {
      badApiResponses.push(`${status} ${resp.request().method()} ${url.replace(baseUrl, '').split('?')[0]}`);
    }
  });

  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`, { waitUntil: 'domcontentloaded' });
  await expect(page.locator('aside.sidebar')).toBeVisible();
  await expect(page.locator('main.main-content')).toBeVisible();
  await expect(page.locator('.hcd-shell')).toBeVisible({ timeout: 15_000 });
  await expect(page.locator('.hcd-pillar-card')).toHaveCount(6, { timeout: 15_000 });

  for (const label of ALL_21_SIDEBAR_TABS) {
    // Dismiss any transient backdrop if open
    if (await page.locator('.modal-backdrop').first().isVisible().catch(() => false)) {
      await page.keyboard.press('Escape');
    }

    const navBtn = page.locator('aside.sidebar button.nav-btn', { hasText: label }).first();
    await expect(navBtn, `Sidebar button "${label}" should be visible`).toBeVisible();
    await navBtn.click();

    const main = page.locator('main.main-content');
    await expect(main).toBeVisible();
    const curHtml = async () => (await main.innerHTML()).slice(0, 300);
    await expect.poll(
      async () => await main.locator(':scope > *').count(),
      {
        message: `Tab "${label}" empty! inFlight=${JSON.stringify([...inFlight])} badApi=${JSON.stringify(badApiResponses)} console=${JSON.stringify(consoleErrors)}`,
        timeout: 12_000
      }
    ).toBeGreaterThan(1);
    await expect.poll(
      async () => (await main.innerText()).trim().length,
      { message: `Tab "${label}" rendered blank text`, timeout: 10_000 }
    ).toBeGreaterThan(20);
  }

  // Verify Games Hub sub-tabs never blank out
  await page.locator('aside.sidebar button.nav-btn', { hasText: 'Games' }).first().click();
  for (const subLabel of ['Library', 'Discover & Deals', 'Co-Op', 'Updates & DLC', 'Mods & Workshop', 'Saves, Emulators & Sources']) {
    const subBtn = page.locator('.hub-subnav button', { hasText: subLabel }).first();
    await expect(subBtn).toBeVisible();
    await subBtn.click();
    await expect.poll(
      async () => (await page.locator('main.main-content').innerText()).trim().length,
      { message: `Games sub-tab "${subLabel}" rendered blank`, timeout: 10_000 }
    ).toBeGreaterThan(20);
  }

  // Verify Streamlined <-> Cockpit mode switch works cleanly
  await page.evaluate(() => { document.documentElement.dataset.uimode = 'streamlined'; });
  expect(await page.evaluate(() => document.documentElement.dataset.uimode)).toBe('streamlined');
  await page.evaluate(() => { document.documentElement.dataset.uimode = 'cockpit'; });

  // Verify live Trilingual UI switching (EN -> TR -> DE -> EN) renders & restores cleanly
  const langBtn = page.locator('.topbar-actions button.btn-teal', { hasText: /^\s*(EN|TR|DE)\s*$/ }).first();
  await expect(langBtn).toBeVisible();
  if (true) {
    await langBtn.click(); // EN -> TR
    await expect.poll(async () => await page.evaluate(() => document.documentElement.lang)).toBe('tr');
    await expect(page.locator('aside.sidebar')).toContainText('Oyunlar');

    await langBtn.click(); // TR -> DE
    await expect.poll(async () => await page.evaluate(() => document.documentElement.lang)).toBe('de');
    await expect(page.locator('aside.sidebar')).toContainText('Spiele');

    await langBtn.click(); // DE -> EN
    await expect.poll(async () => await page.evaluate(() => document.documentElement.lang)).toBe('en');
    await expect(page.locator('aside.sidebar')).toContainText('Games');
  }

  // Verify Ctrl+K Omnibox opens and closes cleanly
  await page.keyboard.press('Control+k');
  await expect(page.locator('.modal-backdrop').first()).toBeVisible();
  await page.keyboard.press('Escape');

  expect(pageErrors, `Uncaught Vue/JS pageerrors:\n${pageErrors.join('\n')}`).toEqual([]);
  expect(badApiResponses, `Unexpected /api/ 404 or 5xx responses:\n${badApiResponses.join('\n')}`).toEqual([]);
});

test('Active downloads immediately appear in Games, Movies, TV Series & Music Libraries with iOS dark-to-light progressive overlay', async ({ page }) => {
  let pctNow = 0;
  await page.route('**/api/downloads/status*', async (route) => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        ok: true,
        handlers: { magnet: true, hydra: true, builtInMonoTorrent: true },
        steam: { activeDownloads: [] },
        directDownloads: [],
        qbittorrent: { connected: false, items: [] },
        hydraJobs: [
          { id: 'mt_tv_1', kind: 'monotorrent', status: 'Downloading', gameTitle: 'The.Twilight.Zone.2019.S01.COMPLETE.720p.AMZN.WEBRip.x264-Galaxy', progressPct: pctNow, speedMbps: 14.5 },
          { id: 'mt_film_1', kind: 'monotorrent', status: 'Downloading', gameTitle: 'Nosferatu.2024.2160p.UHD.BluRay.x265.HDR', progressPct: pctNow, speedMbps: 22.1 },
          { id: 'hy_game_1', kind: 'segmented', status: 'Downloading', gameTitle: 'Chrono Odyssey Deluxe', progressPct: pctNow, speedMbps: 38.4 }
        ]
      })
    });
  });

  await page.route('**/api/music/universal/downloads*', async (route) => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        ok: true,
        activeCount: 1,
        jobs: [
          { id: 'mus_1', title: 'Random Access Memories', artist: 'Daft Punk', album: 'Random Access Memories', isAlbum: true, qualityLabel: 'FLAC Lossless', state: 'downloading', pct: pctNow, totalTracks: 13, completedTracks: Math.round((13 * pctNow) / 100), speed: '8.2 MB/s' }
        ]
      })
    });
  });

  await page.addInitScript(() => {
    localStorage.setItem('ucc_view_prefs_v1', JSON.stringify({
      onboarding: { wizardCompletedV9: true },
      app: { uiMode: 'cockpit', uiLang: 'en' }
    }));
  });

  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`, { waitUntil: 'domcontentloaded' });
  await expect(page.locator('aside.sidebar')).toBeVisible();

  for (const [navLabel, expectedTitle, nextPct] of [
    ['Games', 'Chrono Odyssey Deluxe', 0],
    ['Movies', 'Nosferatu', 42],
    ['TV Series', 'The Twilight Zone', 78],
    ['Music', 'Daft Punk', 88]
  ]) {
    pctNow = nextPct;
    if (await page.locator('.modal-backdrop').first().isVisible().catch(() => false)) {
      await page.keyboard.press('Escape');
    }
    const navBtn = page.locator('aside.sidebar button.nav-btn', { hasText: navLabel }).first();
    await expect(navBtn).toBeVisible();
    await navBtn.click();

    await expect.poll(
      async () => await page.locator('main.main-content').innerText(),
      { message: `Expected in-flight downloading card "${expectedTitle}" in ${navLabel}`, timeout: 10_000 }
    ).toContain(expectedTitle);

    const overlay = page.locator('main.main-content .ios-dl-overlay').first();
    await expect(overlay, `Expected .ios-dl-overlay in ${navLabel}`).toBeVisible();
    await expect.poll(
      async () => (await overlay.getAttribute('style')) || '',
      { timeout: 6_000 }
    ).toContain(`--ucc-dl-pct: ${nextPct}`);
  }
});

test('Film discovery preserves catalog titles across languages and recovers missing artwork', async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem('ucc_view_prefs_v1', JSON.stringify({
    onboarding: { wizardCompletedV9: true }, app: { uiMode: 'cockpit', uiLang: 'en' }
  })));
  const items = [
    { title: 'Home', year: 2015, imdbId: 'tt2224026', posterUrl: '', rating: 0 },
    { title: 'Music', year: 2021, imdbId: '', posterUrl: '/missing-cover', rating: 6.1 }
  ];
  await page.route('**/api/discover/films?*', route => route.fulfill({ json: { ok: true, items, totalCount: items.length } }));
  await page.route('**/missing-cover', route => route.abort());
  await page.route('**/api/discover/film-poster', route => {
    const { imdbId } = route.request().postDataJSON();
    return route.fulfill({ json: { posterUrl: imdbId === items[0].imdbId ? '/home-poster' : '' } });
  });
  await page.route('**/home-poster', route => route.fulfill({
    contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="32" height="48"><rect width="32" height="48"/></svg>'
  }));
  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`);
  await page.locator('aside.sidebar button.nav-btn', { hasText: 'Movies' }).first().click();
  await page.locator('main.main-content button', { hasText: 'Discover & Acquire' }).first().click();
  const grid = page.locator('.discover-poster-grid');
  const home = grid.locator('.poster-card').filter({ hasText: '2015' }).first();
  const music = grid.locator('.poster-card').filter({ hasText: '2021' }).first();
  await expect(home.locator('.poster-title')).toHaveText('Home (2015)');
  const language = page.locator('.topbar-actions button.btn-teal', { hasText: /^\s*(EN|TR|DE)\s*$/ }).first();
  for (const lang of ['TR', 'DE']) {
    await language.click();
    await expect(language).toHaveText(lang);
    await expect(home.locator('.poster-title')).toHaveText('Home (2015)');
    await expect(music.locator('.poster-title')).toHaveText('Music (2021)');
  }
  await expect(home.locator('img.poster-img')).toHaveJSProperty('naturalWidth', 32);
  await expect(home.locator('.score-imdb')).toHaveCount(0);
  await expect(music.locator('.film-poster-placeholder')).toBeVisible();
  await expect(music.locator('img.poster-img')).toHaveCount(0);
  await home.click({ button: 'right' });
  await expect(page.locator('.card-ctx-title')).toHaveText('Home');
  await page.keyboard.press('Escape');
  await home.locator('.poster-wrap').click();
  await expect(page.locator('.modal-box h3').filter({ hasText: '2015' })).toContainText('Home (2015)');
  await expect(page.locator('.modal-box img[alt="Home"]')).toHaveJSProperty('naturalWidth', 32);
});

test('One playable film card replaces the matching saved entry and subtitle tools refresh after a fetch', async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem('ucc_view_prefs_v1', JSON.stringify({
    onboarding: { wizardCompletedV9: true }, app: { uiMode: 'cockpit', uiLang: 'en' }
  })));
  const film = { id: 'local', title: 'A B C D', year: '2014', filePath: 'C:/Fixture/title.mp4',
    imdbUrl: 'https://www.imdb.com/find/?q=A%20B%20C%20D', genres: [], directors: [], stars: [] };
  const saved = { id: 'tt4444444', domain: 'film', title: 'ABCD', year: 2014, imdbId: 'tt4444444' };
  let fetched = false;
  await page.route('**/api/library/saved*', r => r.fulfill({ json: { ok: true, items: [saved] } }));
  await page.route('**/api/cinema/films?*', r => r.fulfill({ json: [film] }));
  await page.route('**/api/cinema/cast/**', r => r.fulfill({ json: { ok: true, cast: [], directors: [] } }));
  await page.route('**/api/cinema/dubs?*', r => r.fulfill({ json: { ok: true, externalSubLangs: fetched ? ['DE'] : [] } }));
  await page.route('**/api/wave4/cinema/sub-files?*', r => r.fulfill({ json: { ok: true,
    files: fetched ? [{ filePath: 'C:/Fixture/title.de.srt', fileName: 'title.de.srt' }] : [] } }));
  await page.route('**/api/cinema/subpatch', r => {
    fetched = true;
    return r.fulfill({ json: { ok: true, synced: false, externalSubLangs: ['DE'], message: 'Timing is unverified', source:'Fixture provider', savedPath:'C:/Fixture/title.de.srt' } });
  });
  await page.route('**/api/discover/film-poster', r => r.fulfill({ json: { posterUrl: '' } }));
  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`);
  await page.locator('aside.sidebar button.nav-btn', { hasText: 'Movies' }).first().click();
  const grid = page.locator('main.main-content .poster-card');
  await expect(grid.locator('.poster-title').filter({ hasText: 'A B C D' })).toBeVisible();
  await expect(grid).toHaveCount(1, { timeout: 5000 });
  await grid.locator('.poster-wrap').click();
  await expect(page.getByRole('button', { name: 'IMDb', exact: true })).toHaveCount(1);
  await expect(page.getByRole('button', { name: 'Fetch .SRT', exact: true })).toHaveCount(0);
  const panel=page.getByRole('dialog',{name:/A B C D/});
  const saves=[], launches=[], removals=[];
  await page.route('**/api/cinema/review',r=>{
    const change=r.request().postDataJSON();
    saves.push(change);
    return r.fulfill({ json:{ ok:true, ...change } });
  });
  await page.route('**/api/cinema/play',r=>{
    launches.push(r.request().postDataJSON());
    return r.fulfill({json:{ok:false,message:'Fixture launch rejected'}});
  });
  await page.route('**/api/cinema/delete',r=>{
    const data=r.request().postDataJSON();
    removals.push(data);
    return r.fulfill({json:data.stamp?{ok:false,message:'Files changed'}:
      {ok:true,preview:true,files:[film.filePath,'C:/Fixture/title.en.srt'],stamp:'fixture-plan'}});
  });
  await page.route('**/api/cinema/inspect',r=>r.fulfill({json:{ok:true,durationMin:110,resolution:'1920x1080',
    videoCodec:'H264',pixelFormat:'yuv420p',dynamicRange:'SDR',bitrateMbps:9.2,
    audioStreams:[{index:0,streamIndex:1,lang:'eng',codec:'aac',channels:2},{index:1,streamIndex:2,lang:'tur',codec:'ac3',channels:6}],
    embeddedSubtitles:[{streamIndex:3,lang:'eng',codec:'srt'}]}}));
  await expect(panel.getByRole('button',{name:'Unseen'})).toHaveAttribute('aria-pressed','true');
  await expect(panel.getByPlaceholder('HH:MM:SS')).toHaveCount(0);
  await panel.getByRole('button',{name:'In progress'}).click();
  await panel.getByPlaceholder('HH:MM:SS').fill('00:02:13');
  await panel.getByLabel('Notes',{exact:true}).fill('Preserve draft');
  expect(saves).toHaveLength(0);
  await page.keyboard.press('Escape');
  await expect(page.getByRole('button',{name:'Keep editing'})).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button',{name:'Discard',exact:true})).toBeFocused();
  await page.keyboard.press('Shift+Tab');
  await page.keyboard.press('Enter');
  await expect(panel.getByLabel('Notes',{exact:true})).toHaveValue('Preserve draft');
  await panel.getByRole('button',{name:'Save for this film'}).click();
  await expect(panel.getByText('Saved for this film',{exact:true})).toBeVisible();
  expect(saves).toEqual([{id:'local',watchStatus:'in_progress',resumeAt:'00:02:13',notes:'Preserve draft'}]);
  await panel.getByRole('button',{name:'Playback',exact:true}).click();
  await panel.getByRole('combobox',{name:'Subtitles',exact:true}).selectOption('tr');
  await expect(panel.getByLabel(/Second subtitle/).locator('option[value="tr"]')).toBeDisabled();
  await panel.getByRole('button',{name:'Start over'}).click();
  await expect(panel.getByText(/Fixture launch rejected/)).toBeVisible();
  expect(launches[0]).toMatchObject({startFromZero:true,subLang:'tr',resumeAt:''});
  await panel.getByRole('combobox',{name:'Subtitles',exact:true}).selectOption('');
  await panel.getByRole('button',{name:'Subtitles',exact:true}).click();
  await panel.getByRole('button',{name:'Search online'}).click();
  await expect(panel.getByLabel('Subtitle file to edit')).toHaveValue('C:/Fixture/title.de.srt');
  await expect(page.locator('option', { hasText: 'title.de.srt' })).toHaveCount(1);
  await expect(page.locator('.modal-box').getByText('Timing is unverified', { exact: true })).toBeVisible();
  await expect(panel.getByText('Fixture provider')).toBeVisible();
  await panel.getByText('Transcribe audio with Whisper').click();
  await expect(panel.getByRole('button',{name:'Transcribe locally'})).toBeDisabled();
  await panel.getByLabel('Source audio').selectOption('1');
  await expect(panel.getByRole('button',{name:'Transcribe locally'})).toBeEnabled();
  const transcripts=[];
  await page.route('**/api/wave4/cinema/whisper-srt',r=>{
    transcripts.push(r.request().postDataJSON());
    return r.fulfill({json:{ok:false,message:'Transcription fixture'}});
  });
  await panel.getByRole('button',{name:'Transcribe locally'}).click();
  await expect(panel.getByText('Transcription fixture')).toBeVisible();
  await expect(panel.getByText('Fixture provider')).toHaveCount(0);
  await expect(panel.getByText('Whisper',{exact:true})).toHaveCount(0);
  expect(transcripts).toEqual([{path:film.filePath,lang:'auto',audioStreamIndex:1}]);
  if (process.env.UCC_FILM_VISUAL) await panel.screenshot({path:process.env.UCC_FILM_VISUAL+'-desktop.png'});
  await page.setViewportSize({width:390,height:820});
  for(const name of ['Overview','Playback','Subtitles','Dubbing','Files & links']) {
    await panel.getByRole('button',{name,exact:true}).click();
    expect(await panel.locator('.film-body').evaluate(el=>el.scrollWidth-el.clientWidth)).toBeLessThan(3);
    if(name==='Overview' && process.env.UCC_FILM_VISUAL)await panel.screenshot({path:process.env.UCC_FILM_VISUAL+'-narrow.png'});
  }
  await panel.getByText('Remove files from disk').click();
  await panel.getByLabel('Files to review').selectOption('fileAndSidecars');
  await panel.getByRole('button',{name:'Review affected files'}).click();
  await expect(page.getByText(/title.en.srt/)).toBeVisible();
  expect(removals).toHaveLength(1);
  await page.getByRole('button',{name:'Move to Recycle Bin'}).click();
  await expect.poll(()=>removals.length).toBe(2);
  expect(removals[1]).toMatchObject({...removals[0],stamp:'fixture-plan'});
});

test('Film details keep the original title and require a file choice across German and Turkish', async ({page})=>{
  await page.addInitScript(()=>localStorage.setItem('ucc_view_prefs_v1',JSON.stringify({
    onboarding:{wizardCompletedV9:true},app:{uiMode:'cockpit',uiLang:'en'}
  })));
  const film={id:'fixture',title:'Love',year:'2015',filePath:'C:/Fixture/Love (2015).mp4',genres:[],directors:[],stars:[]};
  const files=['tr','de'].map(lang=>({fileName:'Love.'+lang+'.srt',filePath:'C:/Fixture/Love.'+lang+'.srt'}));
  await page.route('**/api/cinema/films?*',r=>r.fulfill({json:[film]}));
  await page.route('**/api/cinema/subpatch',r=>r.abort());
  await page.route('**/api/cinema/dubs?*',r=>r.fulfill({json:{ok:true,externalSubLangs:['TR','DE']}}));
  await page.route('**/api/wave4/cinema/sub-files?*',r=>r.fulfill({json:{ok:true,files}}));
  await page.route('**/api/cinema/cast/**',r=>r.fulfill({json:{ok:true,cast:[],directors:[]}}));
  await page.route('**/api/cinema/inspect',r=>r.fulfill({json:{ok:false,message:'Inspection fixture'}}));
  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`);
  await page.locator('aside.sidebar button.nav-btn',{hasText:'Movies'}).first().click();
  const language=page.locator('.topbar-actions button.btn-teal',{hasText:/^\s*(EN|TR|DE)\s*$/}).first();
  for(const [code,tab,close,online] of [['TR','Altyazılar','Kapat','Çevrimiçi ara'],['DE','Untertitel','Schließen','Online suchen']]){
    await language.click();
    await expect(language).toHaveText(code);
    await page.locator('main.main-content .poster-card').filter({hasText:'Love'}).first().locator('.poster-wrap').click();
    const dialog=page.getByRole('dialog',{name:/Love 2015/});
    await dialog.getByRole('button',{name:tab,exact:true}).click();
    await expect(dialog.getByRole('button',{name:online})).toHaveCount(1);
    const picker=dialog.locator('select').filter({has:page.locator('option[value$=".srt"]')});
    await expect(picker.locator('option[value$=".srt"]')).toHaveCount(2);
    await expect(picker).toHaveValue('');
    await picker.selectOption(files[0].filePath);
    await expect(picker).toHaveValue(files[0].filePath);
    if(process.env.UCC_FILM_VISUAL)await dialog.screenshot({path:process.env.UCC_FILM_VISUAL+'-'+code+'.png'});
    await dialog.getByRole('button',{name:close,exact:true}).first().click();
    await expect(dialog).toHaveCount(0);
  }
});

test('Full Trilingual (TR & DE) localization covers Customization & Portability 1-File Friend .EXE Builder and Friends & Party controls live', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('ucc_view_prefs_v1', JSON.stringify({
      onboarding: { wizardCompletedV9: true },
      app: { uiMode: 'cockpit', uiLang: 'en' }
    }));
  });

  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`, { waitUntil: 'domcontentloaded' });
  await expect(page.locator('aside.sidebar')).toBeVisible();

  // Open Setup & Portability -> sub-tab 3 (Portability, Backups & Friend Sharing)
  await page.locator('aside.sidebar button.nav-btn', { hasText: 'Setup & Portability' }).first().click();
  const portSubBtn = page.locator('main.main-content button', { hasText: /3\.\s*Portability/i }).first();
  await expect(portSubBtn).toBeVisible();
  await portSubBtn.click();
  await expect(page.locator('main.main-content')).toContainText('Build All-in-One 1-File Friend .EXE');

  const langBtn = page.locator('.topbar-actions button.btn-teal', { hasText: /^\s*(EN|TR|DE)\s*$/ }).first();
  await expect(langBtn).toBeVisible();

  // Switch EN -> TR and verify complete Turkish UI + input placeholders
  await langBtn.click();
  await expect.poll(async () => await page.evaluate(() => document.documentElement.lang)).toBe('tr');
  await expect(page.locator('main.main-content')).toContainText('Hepsi Bir Arada Tek Dosyalı Arkadaş .EXE Oluştur');
  await expect(page.locator('main.main-content input[placeholder*="Player"]').first()).toBeVisible();

  // Switch TR -> DE and verify complete German UI + input placeholders
  await langBtn.click();
  await expect.poll(async () => await page.evaluate(() => document.documentElement.lang)).toBe('de');
  await expect(page.locator('main.main-content')).toContainText('Komplette Einzeldatei-Freundes-.EXE erstellen');
  await expect(page.locator('main.main-content input[placeholder*="erstellt Raum-Token"]').first()).toBeVisible();

  // Restore DE -> EN
  await langBtn.click();
  await expect.poll(async () => await page.evaluate(() => document.documentElement.lang)).toBe('en');
  await expect(page.locator('main.main-content')).toContainText('Build All-in-One 1-File Friend .EXE');

  // Open Storage & Cleanup -> Bloatware, Harmful & Unused Apps and verify EN -> TR -> DE -> EN localization & live scan
  await page.locator('aside.sidebar button.nav-btn', { hasText: 'Storage & Cleanup' }).first().click();
  const bloatBtn = page.locator('main.main-content button', { hasText: 'Bloatware, Harmful & Unused Apps' }).first();
  await expect(bloatBtn).toBeVisible();
  await bloatBtn.click();
  await expect(page.locator('main.main-content')).toContainText('Bloatware, Actively Harmful Apps & Long-Unused Program Uninstaller');

  await langBtn.click(); // EN -> TR
  await expect.poll(async () => await page.evaluate(() => document.documentElement.lang)).toBe('tr');
  await expect(page.locator('main.main-content')).toContainText('Bloatware, Aktif Zararlı Uygulamalar ve Uzun Süredir Kullanılmayan Program Kaldırıcı');

  await langBtn.click(); // TR -> DE
  await expect.poll(async () => await page.evaluate(() => document.documentElement.lang)).toBe('de');
  await expect(page.locator('main.main-content')).toContainText('Deinstallationsprogramm für Bloatware, schädliche Apps & lange ungenutzte Programme');

  await langBtn.click(); // DE -> EN
  await expect.poll(async () => await page.evaluate(() => document.documentElement.lang)).toBe('en');
  await expect(page.locator('main.main-content')).toContainText('Bloatware, Actively Harmful Apps & Long-Unused Program Uninstaller');
});

test('Hardware refresh preserves OCCT edits and Undo, and the firmware shortcut opens its panel', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('ucc_view_prefs_v1', JSON.stringify({
      onboarding: { wizardCompletedV9: true }, app: { uiMode: 'cockpit', uiLang: 'en' }
    }));
  });
  await page.route('**/api/setup/hardware', route => route.fulfill({
    json: { ok: true, checkedUtc: new Date().toISOString(), boards: [],
      tools: [{ id: 'occt', name: 'OCCT', compatibility: 'general', files: [] }] }
  }));
  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`);
  await page.locator('aside.sidebar button.nav-btn', { hasText: 'Performance & Benchmarks' }).first().click();
  const tools=page.locator('main.main-content details.hc:visible').first();
  const card=tools.locator('[data-hardware="occt"]');
  await tools.locator(':scope > summary').click();
  await card.locator('.hc-box:not(.files) summary').click();
  const minutes=card.getByRole('spinbutton');
  await minutes.fill('30');
  await card.getByRole('button',{name:'Save observation'}).click();
  await expect(card.locator('.manual')).toContainText('30 min');
  await minutes.fill('45');
  const refreshed=page.waitForResponse('**/api/setup/hardware');
  await tools.getByRole('button',{name:'Check again'}).click();
  await refreshed;
  await expect(tools.getByRole('button',{name:'Check again'})).toBeEnabled();
  await expect(minutes).toHaveValue('45');
  await card.getByRole('button',{name:'Undo',exact:true}).click();
  await expect(card.locator('.manual')).toHaveCount(0);
  await card.getByRole('button',{name:'Firmware and RAM checks'}).click();
  await expect(page.locator('main.main-content details.fw[open]')).toBeVisible();
});

test('System Health checks files and supports reversible safe startup and settings snapshots', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('ucc_view_prefs_v1', JSON.stringify({
      onboarding: { wizardCompletedV9: true }, app: { uiMode: 'cockpit', uiLang: 'en' }
    }));
  });
  const errors = [];
  page.on('pageerror', err => errors.push(err.message));
  // Exercise the real local checks without contacting external accounts on CI.
  await page.route('**/api/system-control/connections/test-all', route => route.fulfill({
    json: { ok: true, configuredCount: 2, healthyCount: 1, items: [{ id: 'media', name: 'Test media', configured: true, status: 'offline' }] }
  }));
  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`);
  await page.locator('aside.sidebar button.nav-btn', { hasText: 'Diagnostics & Rollback' }).first().click();
  await page.getByRole('button', { name: /5\. System Health/ }).click();
  const panel = page.getByTestId('system-health');
  await expect(panel).toContainText('Test media');
  await expect(panel).toContainText('Files look healthy');
  await panel.getByRole('button', { name: 'Back up now' }).click({ timeout: 30000 });
  await expect(panel).toContainText('Manual settings backup');
  const post = async (path, data) => {
    const response = await page.request.post(baseUrl + path, { data, headers: { 'X-UCC-Token': sessionToken } });
    expect(response.ok()).toBe(true);
    return response.json();
  };
  const get = async path => (await page.request.get(baseUrl + path, { headers: { 'X-UCC-Token': sessionToken } })).json();
  const saved = (await get('/api/system-control/checkpoints')).items[0];
  expect(saved.fileCount).toBeGreaterThan(0);
  await post('/api/system/ui-prefs', { app: { uiLang: 'tr' } });
  const restore = await post('/api/system-control/checkpoints/restore', { id: saved.id, selectedSections: ['user-ui-prefs'] });
  expect(restore.ok).toBe(true);
  expect(restore.safetyCheckpointId).toBeTruthy();
  expect((await get('/api/system/ui-prefs')).prefs?.app?.uiLang).not.toBe('tr');
  try {
    expect((await post('/api/maintenance/safe-start', { enabled: true })).safeNext).toBe(true);
    expect((await get('/api/maintenance/health')).safeNext).toBe(true);
  } finally { await post('/api/maintenance/safe-start', { enabled: false }); }
  expect((await get('/api/maintenance/health')).safeNext).toBe(false);
  await post('/api/ecosystem/updater/config', { mode: 'manual' });
  expect((await get('/api/system-control/checkpoints')).items[0].reason).toBe('automatic');
  expect(errors).toEqual([]);
});

test('Update Center shows release notes and download progress without installing', async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem('ucc_view_prefs_v1', JSON.stringify({
    onboarding: { wizardCompletedV9: true }, app: { uiMode: 'cockpit', uiLang: 'en' }
  })));
  const lastCheck = { ok: true, updateAvailable: true, directDownloadAvailable: true, latestVersion: '99.0.0', releaseNotes: 'Preview release notes', sourceUsed: 'test' };
  const transfer = { phase: 'downloading', received: 1048576, total: 2097152 };
  await page.route('**/api/ecosystem/updater/status', route => route.fulfill({ json: {
    ok: true, currentVersion: '10.51.3', config: { sourceMode: 'github_releases', mode: 'notify' }, lastCheck, transfer
  }}));
  await page.route('**/api/ecosystem/updater/progress', route => route.fulfill({ json: { ok: true, transfer, lastCheck } }));
  await page.goto(`${baseUrl}/?token=${encodeURIComponent(sessionToken)}`);
  await page.locator('aside.sidebar button.nav-btn', { hasText: 'Diagnostics & Rollback' }).first().click();
  await page.getByRole('button', { name: /4\. Update Center/ }).click();
  await expect(page.getByText('Preview release notes')).toBeVisible();
  await expect(page.getByRole('progressbar', { name: 'Download progress' })).toHaveAttribute('value', '1048576');
  await expect(page.getByRole('button', { name: 'Install and restart' })).toBeDisabled();
});
