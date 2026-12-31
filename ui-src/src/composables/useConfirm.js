import { reactive, watch } from 'vue';
import { t, uiLang, translatePhrase } from './useI18n';

const rawConfirmPayload = {
  title: '',
  message: '',
  confirmText: '',
  cancelText: ''
};

export const confirmState = reactive({
  open: false,
  title: '',
  message: '',
  confirmText: '',
  okText: '',
  cancelText: '',
  danger: false,
  resolveFn: null
});

function syncTranslatedConfirmFields() {
  const lang = uiLang.value || 'en';
  confirmState.title = rawConfirmPayload.title
    ? translatePhrase(rawConfirmPayload.title, lang)
    : t('confirm.defaultTitle', 'Please Confirm Action');
  confirmState.message = rawConfirmPayload.message
    ? translatePhrase(rawConfirmPayload.message, lang)
    : '';
  const resolvedOk = rawConfirmPayload.confirmText
    ? translatePhrase(rawConfirmPayload.confirmText, lang)
    : t('confirm.ok', 'Confirm');
  confirmState.confirmText = resolvedOk;
  confirmState.okText = resolvedOk;
  confirmState.cancelText = rawConfirmPayload.cancelText
    ? translatePhrase(rawConfirmPayload.cancelText, lang)
    : t('confirm.cancel', 'Cancel');
}

watch(uiLang, () => {
  if (confirmState.open) syncTranslatedConfirmFields();
}, { flush: 'sync' });

/**
 * Non-blocking glassmorphic confirmation dialog replacing browser window.confirm().
 * Supports keyboard (Enter = Confirm, Esc = Cancel) and Couch Gamepad (A = Confirm, B = Cancel).
 */
export function askConfirm(messageOrOptions, maybeTitle = '') {
  if (confirmState.open && typeof confirmState.resolveFn === 'function') {
    confirmState.resolveFn(false);
  }

  const opts = typeof messageOrOptions === 'string'
    ? { message: messageOrOptions, title: maybeTitle }
    : (messageOrOptions || {});

  const msg = String(opts.message || '');
  const autoDanger = opts.danger !== undefined
    ? !!opts.danger
    : /\b(delete|remove|uninstall|reset|clear|rollback|revert|recycle|cancel all)\b/i.test(msg);

  return new Promise((resolve) => {
    rawConfirmPayload.title = String(opts.title || '');
    rawConfirmPayload.message = msg;
    rawConfirmPayload.confirmText = String(opts.confirmText || opts.confirmLabel || opts.okText || '');
    rawConfirmPayload.cancelText = String(opts.cancelText || '');
    syncTranslatedConfirmFields();
    confirmState.danger = autoDanger;
    confirmState.resolveFn = resolve;
    confirmState.open = true;
  });
}

export function resolveConfirmModal(accepted) {
  const fn = confirmState.resolveFn;
  confirmState.open = false;
  confirmState.resolveFn = null;
  if (typeof fn === 'function') fn(!!accepted);
}
