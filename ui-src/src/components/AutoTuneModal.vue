<script setup>
import { store, api, notify, loadDashboard, switchTab } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';

function starsText(n) {
  const k = Math.max(0, Math.min(5, Math.round(n || 0)));
  return '★'.repeat(k) + '☆'.repeat(5 - k);
}

function applyMatrixDisplay(d) {
  if (!store.autoTuneModal.recipe || !d?.id) return;
  if (store.autoTuneModal.domain === 'music') {
    if (d.id === 'TvDarkRoom0Nit') store.autoTuneModal.recipe.outputRouting = 'TvDarkRoom0Nit';
  } else {
    store.autoTuneModal.recipe.displayTarget = d.id;
    if (d.id === 'CouchTv800NitFilmmaker') store.autoTuneModal.recipe.peakNits = 800;
  }
  notify(`Selected display combo: ${d.label}`);
}

function applyMatrixAudio(a) {
  if (!store.autoTuneModal.recipe || !a?.id) return;
  const dom = store.autoTuneModal.domain;
  if (dom === 'game') {
    if (a.id === 'DualHeadphonesSame') store.autoTuneModal.recipe.audioAndEq = 'CoupleDualHeadphones';
    else if (a.id === 'DualHeadphonesSplit') store.autoTuneModal.recipe.audioAndEq = 'NucleusSplitHeadphones';
    else store.autoTuneModal.recipe.audioAndEq = 'Surround71Atmos';
  } else if (dom === 'film' || dom === 'tv') {
    if (a.id === 'DualHeadphonesSame') store.autoTuneModal.recipe.audioMode = 'CoupleDualHeadphones';
    else if (a.id === 'TvPlusSpeakers') store.autoTuneModal.recipe.audioMode = 'TvPlusSpeakersRoom';
    else if (a.id === 'SoloSpeakers') store.autoTuneModal.recipe.audioMode = 'SoloSpeakers';
    else store.autoTuneModal.recipe.audioMode = 'Solo71Atmos';
  } else {
    if (a.id === 'DualHeadphonesSame' || a.id === 'SoloHeadphone1' || a.id === 'AllTogether') {
      store.autoTuneModal.recipe.outputRouting = a.id;
    }
  }
  notify(`Selected audio combo: ${a.label} (${a.format})`);
}

async function confirmRecipe() {
  const { domain, title, recipe } = store.autoTuneModal;
  if (!recipe) return false;
  const changes = {
    game: 'GPU preset and display. ' + (recipe.applySharedAudio ? 'Shared audio format and EQ are requested after the game is detected and can persist. ' : '') +
      (recipe.sendTvPictureMode && recipe.displayTarget === 'CouchTv4K120Hgig' ? 'The TV picture mode and HGiG settings can persist. ' : '') +
      'The optional FPS limit can only lower a unique existing RTSS limit while this game has focus.',
    film: 'Display, sound and the shared cinema configuration. Changes can affect other films.',
    tv: 'Display, sound and the shared cinema configuration. Changes can affect other episodes.',
    music: 'Headphone EQ, HeSuVi, 48 kHz stereo output and any selected routing or GPU preset.'
  };
  return await askConfirm('Apply the displayed recipe to ' + title + '?\n' + changes[domain] +
    '\nThese settings can persist after playback. Use Play in the library for your usual Experience settings.',
    'Apply system changes');
}

async function saveOrRunTv(executeAndPlay, resetToAuto = false) {
  if (executeAndPlay) {
    if (!(await confirmRecipe())) return;
    notify(`Auto-tuning & playing ${store.autoTuneModal.title}...`);
  }
  const r = await api('/api/autotune/tv', {
    recipe: store.autoTuneModal.recipe,
    executeAndPlay,
    resetToAuto,
    saveOverride: !resetToAuto
  });
  if (r.recipe) store.autoTuneModal.recipe = r.recipe;
  notify(r.message, !r.ok);
  if (executeAndPlay) store.autoTuneModal.open = false;
}

async function saveOrRunGame(executeAndLaunch, resetToAuto = false) {
  if (executeAndLaunch) {
    if (!(await confirmRecipe())) return;
    notify(`Auto-tuning & launching ${store.autoTuneModal.title}...`);
  }
  const r = await api('/api/autotune/game', {
    recipe: store.autoTuneModal.recipe,
    executeAndLaunch,
    resetToAuto,
    saveOverride: !resetToAuto
  });
  if (r.recipe) store.autoTuneModal.recipe = r.recipe;
  notify(r.message, !r.ok);
  if (executeAndLaunch) {
    store.autoTuneModal.open = false;
    store.gameStudioId = null;
    loadDashboard(false);
  }
}

async function saveOrRunFilm(executeAndPlay, resetToAuto = false) {
  if (executeAndPlay) {
    if (!(await confirmRecipe())) return;
    notify(`Auto-tuning & playing ${store.autoTuneModal.title}...`);
  }
  const r = await api('/api/autotune/film', {
    recipe: store.autoTuneModal.recipe,
    executeAndPlay,
    resetToAuto,
    saveOverride: !resetToAuto
  });
  if (r.recipe) store.autoTuneModal.recipe = r.recipe;
  notify(r.message, !r.ok);
  if (executeAndPlay) {
    store.autoTuneModal.open = false;
    store.filmDossierId = null;
  }
}

async function applyMusic(saveOverride, resetToAuto = false) {
  if (!resetToAuto && !(await confirmRecipe())) return;
  const r = await api('/api/autotune/music', {
    recipe: store.autoTuneModal.recipe,
    saveOverride: !resetToAuto && saveOverride,
    resetToAuto
  });
  if (r.recipe) store.autoTuneModal.recipe = r.recipe;
  notify(r.message, !r.ok);
  loadDashboard(false);
  if (!saveOverride && !resetToAuto) store.autoTuneModal.open = false;
}

async function resetAllDomainOverrides() {
  const dom = store.autoTuneModal.domain || 'all';
  if (!(await askConfirm(`Reset ALL saved custom Auto-Tune overrides in '${dom}' back to hardware auto-detection?`, 'Reset Auto-Tune Overrides'))) return;
  const r = await api('/api/autotune/reset-all', { domain: dom });
  notify(r?.message || `Reset all ${dom} overrides.`, !r?.ok);
  if (r?.ok) {
    if (dom === 'game') await saveOrRunGame(false, true);
    else if (dom === 'film') await saveOrRunFilm(false, true);
    else if (dom === 'tv') await saveOrRunTv(false, true);
    else await applyMusic(false, true);
  }
}
</script>

<template>
  <div v-if="store.autoTuneModal.open" class="modal-backdrop" @click.self="store.autoTuneModal.open = false">
    <div class="modal-box wide">
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:14px;gap:12px;">
        <div>
          <h2 style="font-size:17px;font-weight:800;">Manual system recipe — {{ store.autoTuneModal.title }}</h2>
          <div style="font-size:12px;color:var(--text-muted);margin-top:2px;">{{ store.autoTuneModal.subtitle }}</div>
        </div>
        <button class="btn btn-sm btn-rose" @click="store.autoTuneModal.open = false">✕ Close</button>
      </div>

      <div v-if="store.autoTuneModal.loading" style="padding:20px;color:var(--cyan);">
        Inspecting engine, resolution, HDR capability, anti-cheat guard &amp; audio pipeline...
      </div>

      <template v-else-if="store.autoTuneModal.recipe">
        <div class="btn-row" style="margin-bottom:12px;">
          <span class="badge" :class="store.autoTuneModal.recipe.isUserOverridden ? 'badge-copper' : 'badge-emerald'">
            {{ store.autoTuneModal.recipe.isUserOverridden ? 'Custom User Override Saved' : 'Auto-Detected Hardware Optimal' }}
          </span>
          <span v-if="store.autoTuneModal.recipe.hasAntiCheatGuard" class="badge badge-amber">
            Online Anti-Cheat Guard Active (Zero DLL Injection)
          </span>
          <span class="badge badge-cyan">Frame Generation Strictly OFF</span>
        </div>

        <!-- White-Box Rationale -->
        <div class="explain-box" style="margin-top:0;margin-bottom:14px;">
          <strong class="rec">Why Our Hardware Optimizer Picked This Configuration:</strong>
          <ul style="margin-top:5px;padding-left:18px;">
            <li v-for="(line, i) in (store.autoTuneModal.recipe.rationale || [])" :key="i">{{ line }}</li>
          </ul>
        </div>

        <!-- 1. GAME RECIPE CONTROLS -->
        <div v-if="store.autoTuneModal.domain === 'game'" class="grid-2">
          <div class="card">
            <div class="setting-row">
              <div class="setting-label">Display &amp; Refresh Target</div>
              <select class="select" v-model="store.autoTuneModal.recipe.displayTarget">
                <option value="Desk4K240">{{ store.dash?.profile?.deskDisplayLabel || 'Desk Display' }} (4K / Native)</option>
                <option value="Desk1080p480">{{ store.dash?.profile?.isOwnerRig !== false ? '32" ASUS 1080p @ 480Hz Esports' : 'High-Refresh Esports Mode' }}</option>
                <option value="Desk480CrtShaderBeam">{{ store.dash?.profile?.isOwnerRig !== false ? '32" 480Hz CRT ShaderBeam (60 FPS)' : 'CRT ShaderBeam (60 FPS)' }}</option>
                <option value="CouchTv4K120Hgig">{{ store.dash?.profile?.tvDisplayLabel || 'TV Display' }} (4K @ 120Hz HGiG)</option>
                <option value="SingleMonitorNucleusSplit32">{{ store.dash?.profile?.deskDisplayLabel || 'Desk Display' }} Split-Screen (Nucleus)</option>
                <option value="SingleMonitorNucleusSplit48">{{ store.dash?.profile?.tvDisplayLabel || 'TV Display' }} Split-Screen (Nucleus)</option>
                <option value="DualOledExtended">Both Displays Extended (Nucleus 2-Screen)</option>
              </select>
            </div>
            <div class="setting-row">
              <label class="setting-label"><input type="checkbox" v-model="store.autoTuneModal.recipe.useSessionLimit"> Limit FPS for this session</label>
              <input type="number" class="input" min="1" max="1000" :disabled="!store.autoTuneModal.recipe.useSessionLimit" v-model.number="store.autoTuneModal.recipe.fpsCap" style="width:95px;" />
              <small>Only lowers an existing limit for one confirmed game process. Requires foreground optimization and a unique RTSS profile.</small>
            </div>
            <div class="setting-row">
              <label v-if="store.autoTuneModal.recipe.displayTarget==='CouchTv4K120Hgig'" class="setting-label"><input type="checkbox" v-model="store.autoTuneModal.recipe.sendTvPictureMode"> Request LG HDR Game mode and HGiG after launch</label>
              <div class="setting-label">HDR preference · review permanent changes separately</div>
              <select class="select" v-model="store.autoTuneModal.recipe.hdrPipeline">
                <option value="RenoDx16Bit">RenoDX / Luma 16-Bit Native Shader HDR</option>
                <option value="SpecialKScRgb">Special K 16-Bit scRGB HDR</option>
                <option value="NativeHdr">Native Engine HDR10</option>
                <option value="AutoHdrSafe">Anti-Cheat Safe Windows Auto HDR</option>
                <option value="SdrEsports">Pure Competitive SDR</option>
              </select>
            </div>
          </div>

          <div class="card">
            <div class="setting-row">
              <div class="setting-label">Upscaler &amp; Render API (Zero FG)</div>
              <select class="select" v-model="store.autoTuneModal.recipe.upscalerAndApi">
                <option value="Native4KRaster">Native 4K Rasterization</option>
                <option value="OptiScalerFsr4ZeroFg">OptiScaler FSR 4 INT8 (FrameGen OFF)</option>
                <option value="Dxvk32AsyncVulkan">DXVK 3.2 Vulkan Translation</option>
              </select>
            </div>
            <div class="setting-row">
              <div class="setting-label">GPU Silicon Profile</div>
              <select class="select" v-model="store.autoTuneModal.recipe.gpuProfile">
                <option value="Tuned">{{ store.dash?.profile?.isOwnerRig !== false ? '347W Max OC (2650 MHz / 1165 mV)' : 'Tuned OC Profile' }}</option>
                <option value="Quiet">{{ store.dash?.profile?.isOwnerRig !== false ? '260W Quiet Efficiency (-87W Heat)' : 'Quiet Efficiency Profile' }}</option>
                <option value="Stock">{{ store.dash?.profile?.isAmdGpu === false ? 'Vendor Reference Stock' : 'AMD Reference Stock' }}</option>
              </select>
            </div>
            <div class="setting-row">
              <label class="setting-label"><input type="checkbox" v-model="store.autoTuneModal.recipe.applySharedAudio"> Apply shared audio format and EQ after game detection</label>
              <select class="select" :disabled="!store.autoTuneModal.recipe.applySharedAudio" v-model="store.autoTuneModal.recipe.audioAndEq">
                <option value="Surround71Atmos">HeSuVi surround preset + cinematic EQ</option>
                <option value="Surround71Footsteps">7.1 Discrete -> GSX + FPS Footsteps EQ</option>
                <option value="Surround71Racing">7.1 Discrete -> Sim-Racing Transient EQ</option>
                <option value="CoupleDualHeadphones">Couple 2-Headphone Sync (Same Audio)</option>
                <option value="NucleusSplitHeadphones">Nucleus Split (P1 Primary / P2 Secondary Headset)</option>
                <option value="Compat16Bit48kHz">16-Bit 48kHz Engine Compatibility</option>
              </select>
            </div>
          </div>
        </div>

        <!-- 2. FILM & TV SERIES RECIPE CONTROLS -->
        <div v-else-if="store.autoTuneModal.domain === 'film' || store.autoTuneModal.domain === 'tv'" class="grid-2">
          <div class="card">
            <div class="setting-row">
              <div class="setting-label">MPCVR Shader Chain</div>
              <select class="select" v-model="store.autoTuneModal.recipe.shaderProfile">
                <option value="Reference35mm">Reference 35mm (Preserve Celluloid Grain)</option>
                <option value="Restoration4K">4K Restoration (SuperRes + Deband + Sharpen)</option>
              </select>
            </div>
            <div class="setting-row">
              <div class="setting-label">Display &amp; Tone-Mapping Target</div>
              <select class="select" v-model="store.autoTuneModal.recipe.displayTarget">
                <option value="CurrentActive">Current Active Display (Zero Mode Switch)</option>
                <option value="Desk1300NitFp16">32" ASUS OLED (1,200-Nit FP16 HDR)</option>
                <option value="CouchTv800NitFilmmaker">{{ store.dash?.profile?.tvDisplayLabel || 'TV Display' }} (800-Nit Filmmaker 24p)</option>
              </select>
            </div>
            <div class="setting-row">
              <div class="setting-label">Peak HDR Luminance (Nits)</div>
              <input type="number" class="input" v-model.number="store.autoTuneModal.recipe.peakNits" step="50" style="width:95px;" />
            </div>
          </div>

          <div class="card">
            <div class="setting-row">
              <div class="setting-label">Audio Output Matrix</div>
              <select class="select" v-model="store.autoTuneModal.recipe.audioMode">
                <option value="KeepCurrent">Keep Current Audio Matrix</option>
                <option value="Solo71Atmos">Solo Primary Headset (7.1 HeSuVi Atmos)</option>
                <option value="CoupleDualHeadphones">Couple 2-Headphone Movie Sync</option>
                <option value="TvPlusSpeakersRoom">{{ store.dash?.profile?.tvDisplayLabel || 'TV Display' }} + Desk Speakers Surround</option>
                <option value="SoloSpeakers">Desk / Room Speakers</option>
              </select>
            </div>
            <div class="setting-row">
              <div class="setting-label">Eye-Safe OLED Subtitle Palette</div>
              <select class="select" v-model="store.autoTuneModal.recipe.subtitleStyle">
                <option value="Silver150Nit">150-Nit Neutral Silver (Eye-Safe)</option>
                <option value="WarmCream120Nit">120-Nit Classic 35mm Warm Cream</option>
              </select>
            </div>
          </div>
        </div>

        <!-- 3. MUSIC RECIPE CONTROLS -->
        <div v-else class="grid-2">
          <div class="card">
            <div class="setting-row">
              <div class="setting-label">Primary Headset Parametric EQ</div>
              <select class="select" v-model="store.autoTuneModal.recipe.eqPreset">
                <option value="neutral">RTINGS Neutral Reference (Classical / Jazz / Folk)</option>
                <option value="cinematic">Cinematic Sub-Bass Shelf (Rock / Metal / Action OST)</option>
                <option value="natural">Open Soundstage Vocal Focus</option>
              </select>
            </div>
            <div class="setting-row">
              <div class="setting-label">Listening Output Routing</div>
              <select class="select" v-model="store.autoTuneModal.recipe.outputRouting">
                <option value="KeepCurrent">Keep Current Active Output</option>
                <option value="SoloHeadphone1">Solo Primary Headset</option>
                <option value="DualHeadphonesSame">Couple 2-Headphone Hi-Res Sync</option>
                <option value="TvDarkRoom0Nit">TV 0-Nit Screen-Off Audiophile Room</option>
                <option value="AllTogether">All 4 Room Outputs Together</option>
              </select>
            </div>
          </div>
          <div class="card">
            <div class="setting-row">
              <div class="setting-label">GPU Acoustic Floor</div>
              <select class="select" v-model="store.autoTuneModal.recipe.gpuAcousticMode">
                <option value="Quiet">{{ store.dash?.profile?.isOwnerRig !== false ? '260W Zero-RPM Dead-Silent Room (<50°C Fans OFF)' : 'Quiet Zero-RPM Mode' }}</option>
                <option value="KeepCurrent">Keep Current GPU Profile</option>
              </select>
            </div>
            <div class="setting-hint" style="margin-top:8px;">
              Enforces 2.0 24-Bit Stereo + HeSuVi <code>SurroundOnly</code> so stereo masters stay 100% bit-pure without artificial upmixing.
            </div>
          </div>
        </div>

        <!-- RECOMMENDED SETUP & STAR-RATED EXPERIENCE MATRIX (Display x Audio Combos x Equipment) -->
        <div v-if="store.autoTuneModal.matrixLoading && !store.autoTuneModal.matrix" class="card accent-gold" style="margin-top:12px;padding:10px 12px;font-size:12px;color:var(--text-muted);">
          Scanning connected displays, audio devices &amp; controllers for the Star-Rated Experience Matrix…
        </div>
        <div v-else-if="store.autoTuneModal.matrix" class="card accent-gold" style="margin-top:12px;padding:10px 12px;">
          <div class="card-title" style="margin-bottom:8px;">
            <span>Recommended Setup &amp; Star-Rated Experience Matrix (Click Any Combo to Select)</span>
            <span class="badge badge-gold">{{ store.autoTuneModal.matrix.devicesSummary?.activeOutputs?.length || 0 }} Audio • {{ store.autoTuneModal.matrix.devicesSummary?.controllersConnected || 0 }} Pad(s)</span>
          </div>
          <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(240px,1fr));gap:10px;font-size:11.5px;">
            <div>
              <div style="font-size:10.5px;font-weight:700;text-transform:uppercase;color:var(--text-sky);margin-bottom:5px;">Display Configurations</div>
              <div style="display:flex;flex-direction:column;gap:5px;">
                <button
                  v-for="d in store.autoTuneModal.matrix.displays"
                  :key="d.id"
                  type="button"
                  @click="applyMatrixDisplay(d)"
                  style="text-align:left;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;padding:6px 8px;cursor:pointer;color:var(--text-main);"
                  :style="d.recommended ? 'border-color:var(--emerald);' : ''"
                >
                  <div style="display:flex;justify-content:space-between;gap:6px;">
                    <strong>{{ d.label }}</strong>
                    <span style="color:var(--text-gold);white-space:nowrap;">{{ starsText(d.stars) }}</span>
                  </div>
                  <div style="font-size:10.5px;color:var(--text-muted);">{{ d.recommended ? 'Recommended • ' : '' }}{{ d.why }}</div>
                </button>
              </div>
            </div>

            <div>
              <div style="font-size:10.5px;font-weight:700;text-transform:uppercase;color:var(--text-teal);margin-bottom:5px;">Audio Devices &amp; Combos</div>
              <div style="display:flex;flex-direction:column;gap:5px;">
                <button
                  v-for="a in store.autoTuneModal.matrix.audioCombos"
                  :key="a.id"
                  type="button"
                  @click="applyMatrixAudio(a)"
                  style="text-align:left;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;padding:6px 8px;cursor:pointer;color:var(--text-main);"
                  :style="{ borderColor: a.recommended ? 'var(--emerald)' : 'var(--border)', opacity: a.connected ? 1 : 0.62 }"
                >
                  <div style="display:flex;justify-content:space-between;gap:6px;">
                    <strong>{{ a.label }}</strong>
                    <span style="color:var(--text-gold);white-space:nowrap;">{{ starsText(a.stars) }}</span>
                  </div>
                  <div style="font-size:10.5px;color:var(--text-teal);">{{ a.format }}{{ a.connected ? '' : ' • Not Active' }}</div>
                  <div style="font-size:10.5px;color:var(--text-muted);">{{ a.why }}</div>
                </button>
              </div>
            </div>

            <div>
              <div style="font-size:10.5px;font-weight:700;text-transform:uppercase;color:var(--text-pink);margin-bottom:5px;">Mouse, Keyboard, Controllers &amp; Gear</div>
              <div style="display:flex;flex-direction:column;gap:5px;">
                <button
                  v-for="eq in store.autoTuneModal.matrix.equipment"
                  :key="eq.id"
                  type="button"
                  @click="store.autoTuneModal.open = false; switchTab(eq.tab)"
                  style="text-align:left;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;padding:6px 8px;cursor:pointer;color:var(--text-main);"
                  :style="{ borderColor: eq.recommended ? 'var(--emerald)' : 'var(--border)', opacity: eq.connected ? 1 : 0.65 }"
                >
                  <div style="display:flex;justify-content:space-between;gap:6px;">
                    <strong>{{ eq.label }}</strong>
                    <span style="color:var(--text-gold);white-space:nowrap;">{{ starsText(eq.stars) }}</span>
                  </div>
                  <div style="font-size:10.5px;color:var(--text-muted);">{{ eq.recommended ? 'Recommended • ' : '' }}{{ eq.why }}</div>
                </button>
              </div>
            </div>
          </div>
        </div>

        <p style="color:var(--text-muted);font-size:12px;">Saving keeps this recipe for manual use. Applying it can change system settings and files. Library Play follows your Experience profile.</p>
        <!-- ACTION FOOTER -->
        <div class="btn-row" style="margin-top:12px;">
          <template v-if="store.autoTuneModal.domain === 'game'">
            <button class="btn btn-emerald" @click="saveOrRunGame(true, false)">Apply Recipe &amp; Launch Game Now</button>
            <button class="btn btn-emerald" @click="saveOrRunGame(false, false)">Save Recipe</button>
            <button class="btn btn-amber" @click="saveOrRunGame(false, true)">↺ Reset to Auto-Detected</button>
          </template>
          <template v-else-if="store.autoTuneModal.domain === 'film'">
            <button class="btn btn-emerald" @click="saveOrRunFilm(true, false)">Apply Recipe &amp; Play Film Now</button>
            <button class="btn btn-emerald" @click="saveOrRunFilm(false, false)">Save Recipe</button>
            <button class="btn btn-amber" @click="saveOrRunFilm(false, true)">↺ Reset to Auto-Detected</button>
          </template>
          <template v-else-if="store.autoTuneModal.domain === 'tv'">
            <button class="btn btn-emerald" @click="saveOrRunTv(true, false)">Apply Recipe &amp; Play Episode Now</button>
            <button class="btn btn-emerald" @click="saveOrRunTv(false, false)">Save Recipe</button>
            <button class="btn btn-amber" @click="saveOrRunTv(false, true)">↺ Reset to Auto-Detected</button>
          </template>
          <template v-else>
            <button class="btn btn-emerald" @click="applyMusic(false, false)">Apply Audiophile Chain Now</button>
            <button class="btn btn-emerald" @click="applyMusic(true, false)">Save &amp; Apply Custom Override</button>
            <button class="btn btn-amber" @click="applyMusic(false, true)">↺ Reset to Auto-Detected</button>
          </template>
          <button class="btn btn-rose" style="margin-left:auto;" @click="resetAllDomainOverrides">
            Reset All {{ store.autoTuneModal.domain?.toUpperCase() }} Overrides
          </button>
        </div>
      </template>
    </div>
  </div>
</template>
