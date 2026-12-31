<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { resolveElementTip } from '../data/hoverInfoCatalog';
import {
  uiLang,
  translatePhrase,
  getOriginalNodeEnglishText,
  getOriginalElementAttr
} from '../composables/useI18n';

const tip = ref({ visible: false, title: '', desc: '', tag: '', x: 0, y: 0 });
let activeAnchor = null;
let showTimer = null;

const BLOCK_TAGS = new Set([
  'DIV', 'P', 'LI', 'TR', 'H1', 'H2', 'H3', 'H4', 'H5', 'H6',
  'SECTION', 'HEADER', 'FOOTER', 'ARTICLE', 'DT', 'DD', 'UL', 'OL'
]);

function readEnglishInnerText(el) {
  if (!el) return '';
  if (!el.childElementCount) return getOriginalNodeEnglishText(el);
  const rawInner = el.innerText || '';
  if (!rawInner.includes('\n')) return getOriginalNodeEnglishText(el);

  const chunks = [];
  const walk = (node) => {
    if (!node) return;
    if (node.nodeType === 3) {
      chunks.push(getOriginalNodeEnglishText(node));
      return;
    }
    if (node.nodeType !== 1) return;
    if (node.tagName === 'BR') {
      chunks.push('\n');
      return;
    }
    if (node.tagName === 'SVG' || node.tagName === 'SCRIPT' || node.tagName === 'STYLE') return;
    const isBlock = BLOCK_TAGS.has(node.tagName);
    if (isBlock && chunks.length && !chunks[chunks.length - 1].endsWith('\n')) {
      chunks.push('\n');
    }
    for (let c = node.firstChild; c; c = c.nextSibling) {
      walk(c);
    }
    if (isBlock && chunks.length && !chunks[chunks.length - 1].endsWith('\n')) {
      chunks.push('\n');
    }
  };
  walk(el);
  return chunks.join('').replace(/\n{2,}/g, '\n').trim() || getOriginalNodeEnglishText(el);
}

function wrapEnglishDomView(rootNode) {
  if (!rootNode || typeof Proxy === 'undefined') return rootNode;
  const proxyCache = new Map();

  const wrap = (node) => {
    if (!node || (node.nodeType !== 1 && node.nodeType !== 3)) return node;
    if (node.__rawDom) return node;
    if (proxyCache.has(node)) return proxyCache.get(node);

    const proxy = new Proxy(node, {
      get(target, prop) {
        if (prop === '__rawDom') return target;
        if (prop === 'textContent') return getOriginalNodeEnglishText(target);
        if (prop === 'innerText') return readEnglishInnerText(target);
        if (prop === 'getAttribute') {
          return (attr) => {
            if (attr === 'title' || attr === 'aria-label' || attr === 'placeholder') {
              return getOriginalElementAttr(target, attr);
            }
            if (attr === 'data-ucc-orig-title') {
              return getOriginalElementAttr(target, 'title') || target.getAttribute('data-ucc-orig-title');
            }
            return target.getAttribute(attr);
          };
        }
        if (prop === 'closest') {
          return (sel) => {
            const hit = target.closest(sel);
            return hit ? wrap(hit) : null;
          };
        }
        if (prop === 'querySelector') {
          return (sel) => {
            const hit = target.querySelector(sel);
            return hit ? wrap(hit) : null;
          };
        }
        if (prop === 'selectedOptions') {
          const opts = target.selectedOptions;
          if (!opts || !opts.length) return opts;
          return Array.from(opts, (o) => wrap(o));
        }
        const val = Reflect.get(target, prop, target);
        return typeof val === 'function' ? val.bind(target) : val;
      }
    });

    proxyCache.set(node, proxy);
    return proxy;
  };

  return wrap(rootNode);
}

const displayTitle = computed(() => {
  const lang = uiLang.value || 'en';
  const base = tip.value.title || 'Info';
  return lang === 'en' ? base : translatePhrase(base, lang);
});

const displayDesc = computed(() => {
  const lang = uiLang.value || 'en';
  const base = tip.value.desc || '';
  return lang === 'en' || !base ? base : translatePhrase(base, lang);
});

const displayTag = computed(() => {
  const lang = uiLang.value || 'en';
  const base = tip.value.tag || '';
  return lang === 'en' || !base ? base : translatePhrase(base, lang);
});

function restoreNativeTitle(el) {
  if (!el || !el.getAttribute) return;
  const orig = el.getAttribute('data-ucc-orig-title');
  if (orig !== null) {
    el.setAttribute('title', orig);
    el.removeAttribute('data-ucc-orig-title');
  }
}

function suppressNativeTitle(el) {
  if (!el || !el.hasAttribute || !el.hasAttribute('title')) return;
  const t = el.getAttribute('title');
  if (t !== null) {
    el.setAttribute('data-ucc-orig-title', t);
    el.removeAttribute('title');
  }
}

function place(clientX, clientY, anchor) {
  const w = 300;
  const h = 92;
  const pad = 14;
  let cx = clientX;
  let cy = clientY;
  if ((cx === 0 && cy === 0) && anchor?.getBoundingClientRect) {
    const r = anchor.getBoundingClientRect();
    cx = r.left + r.width / 2;
    cy = r.bottom;
  }
  let x = cx + pad;
  let y = cy + pad;
  if (x + w > window.innerWidth - 10) x = Math.max(10, cx - w - pad);
  if (y + h > window.innerHeight - 10) y = Math.max(10, cy - h - pad);
  tip.value.x = x;
  tip.value.y = y;
}

function hide() {
  if (showTimer) { clearTimeout(showTimer); showTimer = null; }
  if (activeAnchor) { restoreNativeTitle(activeAnchor); activeAnchor = null; }
  tip.value.visible = false;
}

function handleEnter(target, clientX, clientY, immediate = false) {
  if (!target || target.nodeType !== 1) {
    if (activeAnchor && (!target || !activeAnchor.contains?.(target))) hide();
    return;
  }
  const inspectTarget = (uiLang.value || 'en') === 'en' ? target : wrapEnglishDomView(target);
  const found = resolveElementTip(inspectTarget);
  if (!found || !found.info) {
    if (activeAnchor && (!target || !activeAnchor.contains(target))) hide();
    return;
  }
  const anchor = found.anchor?.__rawDom || found.anchor;
  const { info, isNativeTitle } = found;
  if (activeAnchor && activeAnchor !== anchor) restoreNativeTitle(activeAnchor);
  activeAnchor = anchor;
  if (isNativeTitle) suppressNativeTitle(anchor);

  const reveal = () => {
    tip.value = {
      visible: true,
      title: info.title || '',
      desc: info.desc || '',
      tag: info.tag || '',
      x: 0,
      y: 0
    };
    place(clientX, clientY, anchor);
  };

  if (showTimer) clearTimeout(showTimer);
  if (immediate || tip.value.visible) reveal();
  else showTimer = setTimeout(reveal, 100);
}

function onMouseOver(e) {
  handleEnter(e.target, e.clientX, e.clientY, false);
}

function onMouseMove(e) {
  if (tip.value.visible) place(e.clientX, e.clientY, activeAnchor);
}

function onMouseOut(e) {
  if (!activeAnchor) return;
  const rel = e.relatedTarget;
  if (rel && activeAnchor.contains(rel)) return;
  hide();
}

function onFocusIn(e) {
  // Don't hijack typing inside text inputs unless they have explicit title/tip
  const el = e.target;
  if (el && (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA') && !el.hasAttribute('title') && !el.hasAttribute('data-tip')) return;
  handleEnter(el, 0, 0, false);
}

function onKeyDown(e) {
  if (e.key === 'Escape') hide();
}

onMounted(() => {
  document.addEventListener('mouseover', onMouseOver, true);
  document.addEventListener('mousemove', onMouseMove, true);
  document.addEventListener('mouseout', onMouseOut, true);
  document.addEventListener('focusin', onFocusIn, true);
  document.addEventListener('focusout', hide, true);
  document.addEventListener('mousedown', hide, true);
  document.addEventListener('scroll', hide, true);
  document.addEventListener('keydown', onKeyDown, true);
});

onUnmounted(() => {
  hide();
  document.removeEventListener('mouseover', onMouseOver, true);
  document.removeEventListener('mousemove', onMouseMove, true);
  document.removeEventListener('mouseout', onMouseOut, true);
  document.removeEventListener('focusin', onFocusIn, true);
  document.removeEventListener('focusout', hide, true);
  document.removeEventListener('mousedown', hide, true);
  document.removeEventListener('scroll', hide, true);
  document.removeEventListener('keydown', onKeyDown, true);
});
</script>

<template>
  <Teleport to="body">
    <div
      v-if="tip.visible"
      class="ucc-global-tip"
      role="tooltip"
      data-no-i18n
      :style="{ left: `${tip.x}px`, top: `${tip.y}px` }"
    >
      <div v-if="tip.title || tip.tag" class="ucc-tip-head">
        <strong class="ucc-tip-title">{{ displayTitle }}</strong>
        <span v-if="displayTag" class="badge badge-cyan ucc-tip-tag">{{ displayTag }}</span>
      </div>
      <div class="ucc-tip-desc">{{ displayDesc }}</div>
    </div>
  </Teleport>
</template>

<style>
.ucc-global-tip {
  position: fixed;
  z-index: 9998;
  pointer-events: none;
  max-width: 300px;
  min-width: 120px;
  padding: 7px 10px;
  border-radius: var(--radius);
  background: var(--bg-header);
  border: 1px solid var(--cyan);
  box-shadow: 0 10px 26px var(--shadow-lg, rgba(0, 0, 0, 0.55));
}
.ucc-tip-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 8px;
  margin-bottom: 3px;
}
.ucc-tip-title {
  font-size: 11.4px;
  color: var(--text-main);
  line-height: 1.25;
}
.ucc-tip-tag {
  font-size: 9.2px;
  padding: 1px 5px;
  flex-shrink: 0;
}
.ucc-tip-desc {
  font-size: 10.8px;
  color: var(--text-muted);
  line-height: 1.35;
}
</style>
