import { api, SessionError, OfflineError } from './api.js';
import { el, icon, button, iconButton, banner, docsLink, confirm, snackbar } from './dom.js';
import { outlined } from './form.js';
import { showWizard, showSettings, showProgress, interrupted } from './operation.js';
import { t, language, loadTexts, dateTime, size } from './texts.js';

const app = document.getElementById('app');
const areas = { overview: 'home', update: 'deployed_code_update', settings: 'settings', backup: 'backup', cleanup: 'hard_drive' };
const prefersDark = matchMedia('(prefers-color-scheme: dark)');
let state;

/* Appearance */
const appearance = () => localStorage.getItem('appearance') ?? 'system';
const applyAppearance = () => { document.documentElement.dataset.theme = appearance() === 'system' ? (prefersDark.matches ? 'dark' : 'light') : appearance(); };
prefersDark.addEventListener('change', applyAppearance);

function segments(label, options, value, choose) {
  return el('div', { class: 'stack close' }, el('p', { class: 'title-small', id: `segments-${label}` }, label), el('div', { class: 'segments', role: 'group', 'aria-labelledby': `segments-${label}` },
    Object.entries(options).map(([key, text]) => el('button', { type: 'button', class: 'label-large', 'aria-pressed': String(key === value), onclick: () => choose(key) }, text))));
}

function menu() {
  const anchor = el('div', { class: 'anchor' });
  const toggle = iconButton('more_vert', t('ui.more'), () => panel.hidden ? open() : close(), { 'aria-expanded': 'false' });
  const panel = el('div', { class: 'menu', hidden: true },
    segments(t('ui.appearance'), { system: t('ui.system'), light: t('ui.light'), dark: t('ui.dark') }, appearance(), value => { localStorage.setItem('appearance', value); applyAppearance(); close(); anchor.replaceWith(menu()); }),
    segments(t('ui.language'), { de: 'Deutsch', en: 'English' }, language, async value => { await loadTexts(value); show(); }),
    el('hr'), button(t('ui.finish'), 'text', finish));
  const outside = event => { if (!anchor.contains(event.target)) close(); };
  const escape = event => { if (event.key === 'Escape') { close(); toggle.focus(); } };
  function open() { panel.hidden = false; toggle.setAttribute('aria-expanded', 'true'); document.addEventListener('pointerdown', outside); document.addEventListener('keydown', escape); }
  function close() { panel.hidden = true; toggle.setAttribute('aria-expanded', 'false'); document.removeEventListener('pointerdown', outside); document.removeEventListener('keydown', escape); }
  anchor.append(toggle, panel);
  return anchor;
}

async function finish() {
  try { await api('finish', {}); message('check_circle', t('ui.finished')); } catch (error) { handle(error) || snackbar(error.message); }
}

function message(name, text, ...actions) {
  document.title = t('ui.title');
  app.replaceChildren(el('main', { class: 'center' }, icon(name), el('p', { class: 'body-large reading' }, text), ...actions));
}

/** Handles errors of the connection and returns whether it did. */
function handle(error) {
  if (error instanceof SessionError) { login(state ? t('ui.sessionEnded') : undefined); return true; }
  if (error instanceof OfflineError) { message('warning', t('ui.offline'), button(t('ui.reload'), 'tonal', show)); return true; }
  return false;
}

function login(hint) {
  document.title = t('ui.title');
  const error = el('p', { class: 'support error body-small', role: 'alert', id: 'code-error', hidden: true });
  const input = el('input', { id: 'code', class: 'body-large numbers', autocomplete: 'one-time-code', autocapitalize: 'characters', spellcheck: 'false', required: true, maxlength: '9', 'aria-describedby': 'code-error' });
  const field = el('div', { class: 'field' }, outlined(input, `${t('ui.code')} *`), error);
  app.replaceChildren(el('main', { class: 'center' }, icon('lock'), el('h1', { class: 'headline-small' }, t('ui.title')), el('p', { class: 'body-large reading' }, hint ?? t('ui.loginHint')),
    el('form', { class: 'stack close', onsubmit: async event => {
      event.preventDefault();
      try { await api('session', { code: input.value }); await show(); } catch (reason) {
        if (reason instanceof OfflineError) return handle(reason);
        field.classList.add('invalid');
        error.hidden = false;
        error.replaceChildren(icon('error'), el('span', {}, t('ui.codeWrong')));
        input.select();
      }
    } }, field, el('div', { class: 'row middle' }, el('button', { class: 'button tonal label-large' }, t('ui.login'))))));
  input.focus();
}

/** Draws the frame of an area and returns its content element. */
function frame(title, area, wizard = false) {
  document.title = title === t('ui.title') ? title : `${title} - ${t('ui.title')}`;
  const main = el('main', { tabindex: '-1' });
  const navigation = area && state.installed && state.manageable && !state.unfinished && !state.running;
  app.replaceChildren(el('div', { class: `shell ${navigation ? 'navigation' : 'assistant'}` },
    el('header', { class: 'appbar' }, el('h1', { class: 'title-large' }, title), wizard ? null : iconButton('refresh', t('ui.reload'), () => location.reload()), menu()), main,
    navigation ? el('nav', { class: 'main', 'aria-label': t('ui.title') }, el('img', { class: 'logo', src: 'icon.svg', alt: '' }), Object.entries(areas).map(([key, name]) => el('button', { type: 'button', 'aria-current': key === area ? 'page' : undefined, onclick: () => go(key) }, el('span', { class: 'pill' }, icon(name)), el('span', { class: 'label label-medium' }, t(`ui.${key}`))))) : null));
  return main;
}

const go = area => { if (location.hash === `#${area}`) show(); else location.hash = area; };

async function start(request) {
  await api('run', request);
  progress();
}

function progress() {
  const main = frame(t('ui.title'), null, true);
  showProgress(main, { close: () => go(location.hash.slice(1).split('/')[0] || 'overview'), changed: handle, titled: title => { app.querySelector('h1').textContent = title; } });
}

const page = action => async (...values) => { try { await action(...values); } catch (error) { if (!handle(error)) app.querySelector('main').replaceChildren(banner('error', error.message, button(t('ui.reload'), 'text', show))); } };

const wizard = page(async (kind, name, title, initial) => showWizard(frame(title, null, true), { kind, name, title, start, initial, cancel: () => show() }));

const download = (path, label) => el('a', { class: 'icon-button', href: `/api/${path}`, download: '', 'aria-label': label }, icon('download'));

/** Removes stored files after a confirmation and shows the area again. */
const remove = page(async items => {
  if (!await confirm(t('ui.removeQuestion'), items.map(item => item.name).join('\n'), t('ui.remove'), true)) return;
  await api('storage/remove', { ids: items.map(item => item.id) });
  await show();
  snackbar(t('ui.removed'));
});

/** Offers the updates of the services, as soon as they are known. */
async function showUpdates(rows) {
  let updates;
  try { updates = await api('updates'); } catch { return; }
  for (const update of updates) {
    const row = rows.get(update.service);
    if (!row?.isConnected) continue;
    const service = state.services.find(entry => entry.name === update.service);
    const major = Number(service.version?.split('.')[0]);
    const next = update.versions.find(version => Number(version.split('.')[0]) === major) ?? update.versions[0];
    if (update.rebuilt) row.append(updateButton(t('ui.rebuilt'), () => updateOne(update.service)));
    if (next) row.append(updateButton(t('ui.updateTo', next), () => update.service === 'db' ? wizard('postgres', '', t('action.postgres')) : updateOne(update.service)));
  }
  if (updates.length && updates.every(update => !update.checked)) rows.values().next().value.closest('section').append(el('p', { class: 'body-small muted hint' }, t('ui.updatesOffline')));
}

const updateButton = (label, open) => button([icon('deployed_code_update', 'small'), label], 'text', open);
const updateOne = service => wizard('update', '', t('action.update'), Object.fromEntries(state.services.filter(entry => entry.name !== 'mediamtx').map(entry => [`service:${entry.name}`, String(entry.name === service)])));

const views = {
  overview(main) {
    const last = state.backups[0];
    const card = (name, label, value, detail) => el('div', { class: 'card' }, el('div', { class: 'row muted' }, icon(name, 'small'), el('h3', { class: 'title-small' }, label)), el('p', { class: 'title-large value' }, value), detail ? el('p', { class: 'body-small muted' }, detail) : null);
    const rows = new Map();
    main.append(el('div', { class: 'stack' },
      state.manageable ? null : banner('warning', t('error.notManageable')),
      state.updateAvailable ? banner('', t('overview.updateAvailable', state.latest), button(t('action.update'), 'text', () => go('update'))) : null,
      state.postgresMajor && state.postgresMajor < state.latestPostgresMajor && !state.updateAvailable ? banner('', `${t('ui.postgres', state.latestPostgresMajor)}. ${t('ui.postgresText', state.postgresMajor)}`, button(t('action.update'), 'text', () => wizard('postgres', '', t('action.postgres')))) : null,
      el('div', { class: 'cards' }, card('home', t('ui.installation'), state.instance ?? '–', state.folder), card('deployed_code_update', t('ui.version'), state.version ?? '–'),
        card('database', t('ui.storage'), size(state.freeBytes), t('ui.ofTotal', size(state.totalBytes))), card('backup', t('ui.lastBackup'), last ? dateTime(last.created) : t('ui.never'))),
      el('section', {}, el('h2', { class: 'title-small' }, t('ui.services')), el('ul', { class: 'list' }, state.services.map(service => {
        const updates = el('div', { class: 'row end' }, state.updateAvailable && ['identity', 'media'].includes(service.name) ? updateButton(t('ui.updateTo', state.latest), () => go('update')) : null);
        rows.set(service.name, updates);
        return el('li', { class: 'wraps' }, el('div', { class: 'grow' }, el('span', { class: 'body-large' }, t(`service.${service.name}`)), el('span', { class: 'body-medium muted' }, service.version ? `${service.version}, ${service.image.split('@')[0]}` : service.image.split('@')[0])), updates,
          el('span', { class: `badge label-medium ${service.ready ? '' : 'warning'}` }, icon(service.ready ? 'check_circle' : 'warning', 'small'), t(service.ready ? 'ui.ready' : 'ui.notReady')));
      }))),
      state.manageable ? el('section', {}, el('h2', { class: 'title-small' }, t('ui.guides')), el('ul', { class: 'list' }, state.guides.map(guide => el('li', {},
        el('div', { class: 'grow' }, el('span', { class: 'body-large' }, guide.title), el('span', { class: 'body-medium muted' }, guide.text)), button(t('ui.start'), 'text', () => wizard('guide', guide.id, guide.title)))),
        el('li', {}, el('div', { class: 'grow' }, el('span', { class: 'body-large' }, t('action.passwords')), el('span', { class: 'body-medium muted' }, t('passwords.text'))), button(t('ui.start'), 'text', () => wizard('passwords', '', t('action.passwords')))),
        state.pages && el('li', {}, el('div', { class: 'grow' }, el('span', { class: 'body-large' }, t('action.pages')), el('span', { class: 'body-medium muted' }, t('pages.text'))), button(t('ui.start'), 'text', () => wizard('pages', '', t('action.pages')))))) : actions(['backup', 'export', 'logs'])));
    if (state.manageable) showUpdates(rows);
  },
  update: async main => {
    const content = el('div');
    main.append(el('div', { class: 'stack' }, state.updateAvailable ? banner('', t('overview.updateAvailable', state.latest)) : banner('success', t('ui.current')), content));
    await showWizard(content, { kind: 'update', title: t('ui.update'), start });
  },
  settings: async main => showSettings(main, { start, area: location.hash.split('/')[1], guided: [...guided()] }),
  backup(main) {
    const restore = async backup => {
      const plan = await api('plan', { kind: 'restore', name: backup.name });
      if (await confirm(t('ui.restoreQuestion'), plan.notes.map(note => note.text).join('\n'), t('ui.restore'), true)) await start({ kind: 'restore', name: backup.name, answers: {} });
    };
    main.append(el('div', { class: 'stack' }, el('div', { class: 'stack close reading' }, el('p', { class: 'body-large' }, t('backup.records')), el('p', { class: 'body-large' }, t('backup.keys'), ' ', docsLink('setup/backend/media#livestreams'))),
      el('div', { class: 'row' }, button(t('action.backup'), 'tonal', page(() => start({ kind: 'backup' })))),
      state.backups.length ? el('ul', { class: 'list' }, state.backups.map(backup => el('li', { class: 'wraps' }, el('div', { class: 'grow' }, el('span', { class: 'body-large' }, dateTime(backup.created)),
        el('span', { class: 'body-medium muted' }, `${t(Object.keys(backup.dumps).length ? 'backup.full' : 'backup.configuration')}${backup.identity ? `, ${backup.identity}` : ''}`)),
      el('div', { class: 'row end' }, button(t('ui.restore'), 'text', page(() => restore(backup))), download(`backups/${encodeURIComponent(backup.name)}`, t('ui.downloadZip')), iconButton('delete', t('ui.remove'), () => remove([{ id: `backup:${backup.name}`, name: dateTime(backup.created) }]))))))
        : el('p', { class: 'body-large muted' }, t('ui.noBackups'))));
  },
  cleanup: async main => {
    const items = await api('storage');
    const exports = el('section', {}, el('h2', { class: 'title-small' }, t('ui.export')), actions(['export', 'logs']));
    if (!items.length) return main.append(el('div', { class: 'stack' }, exports));
    const selected = new Set();
    const boxes = new Map(items.map(item => [item, el('input', { type: 'checkbox', class: 'checkbox', id: `stored-${item.id}`, onchange: event => { event.target.checked ? selected.add(item) : selected.delete(item); update(); } })]));
    const removeSelected = button('', 'tonal', () => remove([...selected]));
    const update = () => {
      removeSelected.disabled = selected.size === 0;
      removeSelected.textContent = t('ui.removeSelected', selected.size, size([...selected].reduce((sum, item) => sum + item.bytes, 0)));
    };
    update();
    main.append(el('div', { class: 'stack' }, exports, el('section', {}, el('h2', { class: 'title-small' }, t('action.cleanup')), el('p', { class: 'body-large reading spaced' }, t('ui.cleanupText')),
      el('div', { class: 'row' }, removeSelected, button(t('ui.selectAll'), 'text', () => { const all = selected.size < items.length; boxes.forEach((box, item) => { box.checked = all; all ? selected.add(item) : selected.delete(item); }); update(); }))),
      [...new Set(items.map(item => item.kind))].map(kind => el('section', {}, el('h2', { class: 'title-small' }, t(`stored.${kind}`)), el('ul', { class: 'list' }, items.filter(item => item.kind === kind).map(item => el('li', {}, boxes.get(item),
        el('label', { class: 'grow', for: `stored-${item.id}` }, el('span', { class: 'body-large' }, item.name), el('span', { class: 'body-medium muted' }, dateTime(item.created))), el('span', { class: 'body-medium numbers' }, size(item.bytes)), kind === 'export' ? download(`exports/${encodeURIComponent(item.name)}`, t('ui.download')) : null)))))));
  }
};

/** The guided changes, also listed next to the settings. */
function guided() {
  return [...state.guides.map(guide => [guide.title, () => wizard('guide', guide.id, guide.title)]), [t('action.passwords'), () => wizard('passwords', '', t('action.passwords'))], ...(state.pages ? [[t('action.pages'), () => wizard('pages', '', t('action.pages'))]] : [])];
}

function actions(kinds) {
  const notes = { export: 'export.note', logs: 'logs.note', backup: 'backup.databasesOnly' };
  return el('ul', { class: 'list' }, kinds.map(kind => el('li', {}, el('div', { class: 'grow' }, el('span', { class: 'body-large' }, t(`action.${kind}`)), el('span', { class: 'body-medium muted' }, t(notes[kind]))),
    button(t('ui.start'), 'text', kind === 'logs' ? () => wizard('logs', '', t('action.logs')) : page(() => start({ kind }))))));
}

/** Shows the current area. */
async function show() {
  try {
    state = await api('overview');
    if (state.running) return progress();
    if (state.unfinished) return frame(t('ui.title')).append(interrupted(state.unfinished, { changed: progress, close: show }));
    if (!state.installed) return welcome();
    const requested = location.hash.slice(1).split('/')[0];
    const area = state.manageable && requested in areas ? requested : 'overview';
    await page(async () => views[area](frame(t(`ui.${area}`), area)))();
  } catch (error) { if (!handle(error)) message('error', error.message, button(t('ui.reload'), 'tonal', show)); }
}

function welcome() {
  frame(t('ui.title')).append(el('div', { class: 'welcome' }, icon('home'), el('p', { class: 'body-large' }, t('ui.welcomeText'), ' ', docsLink('setup/backend')),
    el('div', { class: 'row middle' }, button(t('ui.start'), 'tonal', () => wizard('install', '', t('ui.welcome'))))));
}

applyAppearance();
await loadTexts();
addEventListener('hashchange', show);
await show();
