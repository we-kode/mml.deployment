import { t } from './texts.js';

const documentation = 'https://we-kode.github.io/mml.project/';

/** Creates an element. Texts are never interpreted as HTML. */
export function el(name, attributes = {}, ...children) {
  const element = document.createElement(name);
  for (const [key, value] of Object.entries(attributes)) {
    if (value === undefined || value === null || value === false) continue;
    if (key.startsWith('on')) element.addEventListener(key.slice(2), value);
    else if (key in element && key !== 'list' && typeof value !== 'string') element[key] = value;
    else element.setAttribute(key, value === true ? '' : value);
  }
  element.append(...children.flat().filter(child => child !== null && child !== undefined && child !== false));
  return element;
}

/** Creates a decorative icon. */
export const icon = (name, classes = '') => el('span', { class: `icon ${classes}`, 'aria-hidden': 'true' }, name);

/** Creates a button with text. */
export const button = (label, kind, onclick, options = {}) => el('button', { type: 'button', class: `button label-large ${kind}`, onclick, ...options }, ...[label].flat());

/** Creates a button with an icon, its label is also the tooltip. */
export const iconButton = (name, label, onclick, options = {}) => el('button', { type: 'button', class: 'icon-button', 'aria-label': label, onclick, ...options }, icon(name));

/** Creates a link to a page of the documentation. */
export const docsLink = page => page ? el('a', { href: documentation + page, target: '_blank', rel: 'noopener noreferrer', 'aria-label': `${t('ui.docs')}, ${t('ui.newTab')}` }, t('ui.docs')) : null;

/** Creates a banner. */
export const banner = (kind, text, ...actions) => el('div', { class: `banner ${kind}`, role: kind === 'error' ? 'alert' : 'status' },
  icon({ error: 'error', warning: 'warning', success: 'check_circle' }[kind] ?? 'info'), el('p', { class: 'grow body-medium' }, text), ...actions);

/** Shows a short confirmation. */
export function snackbar(text) {
  const element = document.getElementById('snackbar');
  element.textContent = text;
  clearTimeout(snackbar.timer);
  snackbar.timer = setTimeout(() => { element.textContent = ''; }, 5000);
}

/** Asks for a confirmation and returns whether it was given. */
export function confirm(title, text, action, danger = false) {
  return new Promise(resolve => {
    const close = value => { dialog.close(); dialog.remove(); resolve(value); };
    const dialog = el('dialog', { role: 'alertdialog', 'aria-labelledby': 'dialog-title', 'aria-describedby': 'dialog-text', oncancel: event => { event.preventDefault(); close(false); } },
      el('h2', { id: 'dialog-title', class: 'headline-small' }, title),
      el('p', { id: 'dialog-text', class: 'body-medium' }, text),
      el('div', { class: 'row end' }, button(t('ui.cancel'), 'text', () => close(false)), button(action, danger ? 'filled danger' : 'filled', () => close(true), { autofocus: true })));
    document.body.append(dialog);
    dialog.showModal();
  });
}
