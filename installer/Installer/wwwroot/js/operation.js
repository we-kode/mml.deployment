import { api } from './api.js';
import { el, icon, button, iconButton, banner, docsLink, confirm, snackbar } from './dom.js';
import { createField, createFields, isVisible, askCertificate } from './form.js';
import { t, local } from './texts.js';

const groups = ['services', 'general', 'address', 'proxy', 'storage', 'livestreams', 'records', 'logs', 'files', 'passwords', 'keys', 'pages', 'admin'];
const stepIcons = { open: 'radio_button_unchecked', running: 'progress_activity', done: 'check_circle', failed: 'error' };

const noteList = notes => el('ul', { class: 'steps' }, notes.map(note => el('li', {}, icon('info', 'small'), el('p', { class: 'body-medium' }, note.text, ' ', docsLink(note.docs)))));

/** Keeps answers and errors of a request and asks the server after every change. */
class Answers {
  constructor(kind, name, answers = {}) {
    this.request = { kind, name: name ?? '', answers: { ...answers } };
    this.touched = new Set();
    this.version = 0;
  }

  async load() {
    const version = ++this.version;
    const plan = await api('plan', this.request);
    if (version === this.version) this.plan = plan;
  }

  get values() { return { ...this.plan.values, ...this.request.answers }; }

  get visible() { return this.plan.fields.filter(field => isVisible(field, this.values)); }

  set(key, value) {
    this.request.answers[key] = value;
    this.touched.add(key);
  }
}

const shortTitle = page => t(`step.${page}`) === `step.${page}` ? t(`group.${page}`) : t(`step.${page}`);
const pageTitle = page => page === 'summary' ? t('ui.summary') : t(`group.${page}`);

/** Returns the entered value as text without showing secrets. */
function shown(field, value) {
  if (field.type === 'password') return value ? t('ui.entered') : t('ui.random');
  if (field.type === 'bool') return t(value === field.on ? 'ui.yes' : 'ui.no');
  if (field.type === 'choice') return local(field.options.find(option => option.value === value)?.label) || '–';
  return ['document', 'merge'].includes(field.type) ? t('ui.entered') : value || '–';
}

/** Shows the questions step by step, then the summary. */
export async function showWizard(root, { kind, name, title, start, cancel, initial }) {
  const answers = new Answers(kind, name, initial);
  await answers.load();
  let current = null;
  let timer;
  const visited = new Set();

  const pages = () => [...groups.filter(group => answers.visible.some(field => field.group === group && !field.locked)), 'summary'];
  const fieldsOf = page => answers.visible.filter(field => field.group === page);
  const isComplete = page => fieldsOf(page).every(field => !answers.plan.errors[field.key]);

  function open(page) {
    clearTimeout(timer);
    current = page;
    render();
  }

  /** The entries of all pages, each can be opened again. */
  const overview = all => el('section', {}, el('h2', { class: 'title-small' }, t('ui.yourAnswers')), el('ul', { class: 'list' }, all.slice(0, -1).map(page => el('li', { class: 'entries' },
    el('div', { class: 'grow' }, el('h3', { class: 'body-large' }, pageTitle(page)), el('dl', {}, fieldsOf(page).filter(field => field.type !== 'info' && (field.type === 'password' || answers.values[field.key] || answers.plan.errors[field.key])).map(field => {
      const error = answers.plan.errors[field.key];
      return el('div', { class: 'body-medium' }, el('dt', { class: 'muted' }, field.section ? `${local(field.section)}, ${local(field.label)}` : local(field.label)), el('dd', {}, shown(field, answers.values[field.key] ?? '')),
        error ? el('dd', { class: 'support error body-small' }, icon('error'), el('span', {}, error)) : null);
    }))), iconButton('edit', t('ui.edit', pageTitle(page)), () => open(page))))));

  function render(focus = true) {
    const all = pages();
    if (!all.includes(current)) current = all[0];
    visited.add(current);
    const index = all.indexOf(current);
    const last = index === all.length - 1;
    const fields = fieldsOf(current);
    const controls = new Map();
    const next = button(last ? t('ui.start') : t('ui.next'), 'tonal', proceed);
    const general = el('div', { 'aria-live': 'polite' });
    const steps = all.map((page, position) => el('button', { type: 'button', class: 'label-medium', 'aria-current': position === index ? 'step' : undefined, 'aria-label': pageTitle(page), onclick: () => { if (page !== current) open(page); } }, el('span', {}, shortTitle(page))));

    function update() {
      for (const [key, control] of controls) control.showError?.(answers.touched.has(key) ? answers.plan.errors[key] : null);
      next.disabled = last ? Object.keys(answers.plan.errors).length > 0 || answers.plan.steps.length === 0 : !isComplete(current);
      // Every page up to the first incomplete one can be opened, if it was open before.
      steps.forEach((step, position) => { step.disabled = position > index && !(visited.has(all[position]) && all.slice(0, position).every(isComplete)); });
      general.replaceChildren(...(answers.plan.errors[''] && (answers.touched.size > 0 || last || kind !== 'update') ? [banner('error', answers.plan.errors[''])] : []));
    }

    const shape = () => answers.visible.map(entry => entry.key).join() + pages().join();

    function change(field, value) {
      const before = shape();
      answers.set(field.key, value);
      next.disabled = true;
      clearTimeout(timer);
      timer = setTimeout(async () => {
        try {
          await answers.load();
          if (shape() === before) return update();
          const active = document.activeElement?.id;
          render(false);
          document.getElementById(active)?.focus();
        } catch (error) { general.replaceChildren(banner('error', error.message)); }
      }, 300);
    }

    async function proceed() {
      clearTimeout(timer);
      next.disabled = true;
      try {
        await answers.load();
        if (last) await start(answers.request);
        else if (isComplete(current)) open(pages()[index + 1]);
        else {
          fields.forEach(field => answers.touched.add(field.key));
          update();
        }
      } catch (error) {
        general.replaceChildren(banner('error', error.message));
        next.disabled = false;
      }
    }

    async function uploadCertificate() {
      const stored = await askCertificate(files => api('certificate', files));
      if (!stored) return;
      answers.set('certificate', stored.name);
      await answers.load();
      render(false);
      snackbar(t('ui.uploaded'));
    }

    const create = field => {
      const control = createField(field, answers.values[field.key] ?? '', value => change(field, value));
      controls.set(field.key, control);
      return field.key === 'certificate' ? el('div', { class: 'stack close' }, control, el('div', { class: 'row' }, button([icon('upload', 'small'), t('ui.uploadCertificate')], 'text', uploadCertificate),
        button([icon('refresh', 'small'), t('ui.check')], 'text', async () => { answers.touched.add('certificate'); await answers.load(); render(false); }))) : control;
    };
    const content = last
      ? [all.length > 1 ? overview(all) : null, answers.plan.notes.length ? el('section', {}, el('h2', { class: 'title-small' }, t('ui.todo')), noteList(answers.plan.notes)) : null,
        answers.plan.steps.length ? el('section', {}, el('h2', { class: 'title-small' }, t('ui.steps')), el('ol', { class: 'steps' }, answers.plan.steps.map(step => el('li', {}, icon('chevron_right', 'small'), el('p', { class: 'body-medium' }, step.title))))) : null]
      : [el('form', { class: 'form', novalidate: true, onsubmit: event => { event.preventDefault(); if (!next.disabled) proceed(); } }, createFields(fields, create), el('button', { type: 'submit', hidden: true }))];
    // The marked step already names the page. Without room for the names this heading is shown instead.
    const heading = el('h2', { class: `title-medium step-title ${all.length > 1 ? '' : 'single'}`, tabindex: '-1' }, all.length > 1 ? `${t('ui.progress', index + 1, all.length)}: ${pageTitle(current)}` : title);
    root.replaceChildren(el('div', { class: 'wizard' },
      all.length > 1 ? el('nav', { class: 'stepper', 'aria-label': t('ui.progress', index + 1, all.length) }, el('ol', {}, steps.map((step, position) => el('li', { class: position < index ? 'done' : '' }, step)))) : null,
      el('div', { class: 'stack' }, heading, ...content.filter(Boolean), general,
        el('div', { class: 'row between' }, index > 0 ? button(t('ui.back'), 'text', () => open(all[index - 1])) : cancel ? button(t('ui.cancel'), 'text', cancel) : el('span'), next))));
    update();
    if (focus) {
      heading.focus({ preventScroll: true });
      scrollTo({ top: 0 });
    }
  }

  render(false);
}

/** Shows the settings, one area at a time. Changes of all areas are saved together. */
export async function showSettings(root, { start, area, guided }) {
  const areas = ['general', 'proxy', 'database', 'cache', 'messagebus', 'identity', 'records', 'federation', 'livestreams', 'logs', 'paths'];
  const answers = new Answers('settings');
  await answers.load();
  let current = area;
  let timer;
  let expert = false;

  function render() {
    const available = areas.filter(group => answers.visible.some(field => field.group === group));
    if (!available.includes(current)) current = available[0];
    history.replaceState(null, '', `#settings/${current}`);
    const controls = new Map();
    const save = button(t('ui.save'), 'tonal', submit, { disabled: true });
    const discard = button(t('ui.discardChanges'), 'text', async () => {
      if (await confirm(t('ui.discardChangesQuestion'), t('ui.discardChangesText'), t('ui.discard'), true)) showSettings(root, { start, area: current, guided });
    });
    const count = el('p', { class: 'body-medium grow', role: 'status' });
    const bar = el('div', { class: 'savebar' }, count, discard, save);
    const message = el('div');
    const entries = available.map(group => el('button', { type: 'button', class: 'label-large', 'aria-current': group === current ? 'page' : undefined, onclick: () => { current = group; render(); scrollTo({ top: 0 }); } }, el('span', { class: 'grow' }, t(`group.${group}`))));

    function update() {
      for (const [key, control] of controls) control.showError?.(answers.touched.has(key) ? answers.plan.errors[key] : null);
      const changed = Object.keys(answers.request.answers).length;
      bar.hidden = changed === 0;
      count.textContent = t('ui.changes', changed);
      save.disabled = Object.keys(answers.plan.errors).length > 0 || answers.plan.steps.length === 0;
      entries.forEach((entry, index) => {
        const wrong = answers.visible.some(field => field.group === available[index] && answers.plan.errors[field.key]);
        entry.querySelector('.icon')?.remove();
        if (wrong) entry.append(icon('error', 'small error'));
      });
    }

    function change(field, value) {
      const before = answers.visible.map(entry => entry.key).join();
      answers.set(field.key, value);
      if (value === answers.plan.values[field.key]) delete answers.request.answers[field.key];
      save.disabled = true;
      clearTimeout(timer);
      timer = setTimeout(async () => {
        try {
          await answers.load();
          if (answers.visible.map(entry => entry.key).join() === before) return update();
          const active = document.activeElement?.id;
          render();
          document.getElementById(active)?.focus();
        } catch (error) { message.replaceChildren(banner('error', error.message)); }
      }, 300);
    }

    async function submit() {
      const steps = answers.plan.steps.slice(1, -1).map(step => step.title).join('\n');
      if (await confirm(`${t('ui.save')}?`, steps, t('ui.save'))) {
        try { await start(answers.request); } catch (error) { message.replaceChildren(banner('error', error.message)); }
      }
    }

    const create = field => {
      const control = createField(field, answers.values[field.key] ?? '', value => change(field, value));
      controls.set(field.key, control);
      if (field.key !== 'CERT_NAME') return control;
      return el('div', { class: 'stack close' }, control, el('div', { class: 'row' }, button([icon('upload', 'small'), t('ui.uploadCertificate')], 'text', async () => {
        const stored = await askCertificate(files => api('certificate', files));
        if (!stored) return;
        answers.set('CERT_NAME', stored.name);
        await answers.load();
        render();
        snackbar(t('ui.uploaded'));
      })));
    };
    const shown = answers.visible.filter(field => field.group === current);
    const advanced = shown.filter(field => field.advanced);
    const experts = advanced.length ? el('details', { class: 'experts', open: expert || advanced.some(field => answers.touched.has(field.key)), ontoggle: event => { expert = event.target.open; } },
      el('summary', { class: 'title-small' }, icon('expand_more'), t('ui.advanced')), el('div', { class: 'form' }, el('p', { class: 'body-medium muted' }, t('ui.advancedText')), createFields(advanced, create))) : null;
    root.replaceChildren(el('div', { class: 'areas' },
      el('nav', { class: 'subnav', 'aria-label': t('ui.areas') }, entries, el('hr'), guided.map(([label, open]) => el('button', { type: 'button', class: 'label-large', onclick: open }, el('span', { class: 'grow' }, label), icon('chevron_right', 'small')))),
      el('div', { class: 'stack' }, el('h2', { class: 'title-medium' }, t(`group.${current}`)), el('div', { class: 'form' }, createFields(shown.filter(field => !field.advanced), create), experts ?? ''),
        answers.plan.notes.length ? noteList(answers.plan.notes) : null, message, bar)));
    update();
    root.querySelector('[aria-current]')?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  }

  render();
}

/** Shows the progress of the running operation and its result. */
export function showProgress(root, { close, changed, titled }) {
  let open = false;
  let shown = '';
  const heading = el('h2', { class: 'title-medium row', tabindex: '-1' });

  async function poll() {
    if (!root.isConnected) return;
    let state;
    try { state = await api('operation'); } catch (error) {
      if (changed(error)) return;
      return setTimeout(poll, 2000);
    }
    if (!state) return close();
    const running = state.status === 'running';
    if (running) setTimeout(poll, 1000);
    const next = JSON.stringify(state);
    if (next === shown) return;
    shown = next;
    const done = state.steps.filter(step => step.status === 'done').length;
    heading.replaceChildren(...(running ? [t('ui.running')] : [icon(state.status === 'done' ? 'check_circle' : 'error', state.status === 'done' ? 'filled success' : 'filled error'), t(state.status === 'done' ? 'ui.done' : 'ui.failed')]));
    titled(t(`action.${state.kind}`));
    root.replaceChildren(el('div', { class: 'stack' }, heading,
      state.status === 'done' && state.results.length ? result(state) : null,
      state.status === 'done' && state.notes.length ? el('section', {}, el('h2', { class: 'title-small' }, t('ui.todo')), noteList(state.notes)) : null,
      state.status === 'failed' ? banner('error', state.error) : null,
      running ? el('div', { class: 'stack close' }, el('p', { class: 'body-medium muted', role: 'status' }, t('ui.progress', Math.min(done + 1, state.steps.length), state.steps.length)), el('progress', { max: state.steps.length, value: done, 'aria-label': t('ui.running') })) : null,
      el('ol', { class: 'steps' }, state.steps.map(step => el('li', { class: step.status }, icon(stepIcons[step.status], step.status === 'done' ? 'filled success' : step.status === 'failed' ? 'filled error' : ''), el('p', { class: 'body-medium' }, step.title, el('span', { class: 'visually-hidden' }, `, ${t(`status.${step.status}`)}`), step.status === 'failed' && step.docs ? [' ', docsLink(step.docs)] : null)))),
      state.log.length ? el('details', { open, ontoggle: event => { open = event.target.open; } }, el('summary', { class: 'label-large' }, t('ui.details')), el('pre', {}, state.log.join('\n'))) : null,
      running ? null : el('div', { class: 'row' }, button(t(state.status === 'failed' ? 'ui.next' : 'ui.close'), 'tonal', close))));
    if (!running) heading.focus();
  }

  poll();
}

function result(state) {
  const install = state.kind === 'install';
  return el('section', {}, el('h2', { class: 'title-small' }, t('ui.results')), install ? el('p', { class: 'body-medium reading spaced' }, t('ui.resultsHint')) : null,
    el('ul', { class: 'list' }, state.results.map(entry => el('li', {}, el('div', { class: 'grow' }, el('span', { class: 'body-medium muted' }, entry.label), el('span', { class: 'body-large' }, entry.value)),
      entry.download ? el('a', { class: 'button tonal label-large', href: `/api/exports/${encodeURIComponent(entry.value)}`, download: entry.value }, icon('download', 'small'), t('ui.download')) : iconButton('content_copy', t('ui.copy'), () => copy(entry.value))))));
}

/** Copies a text, also without https, where the clipboard api is not available. */
function copy(text) {
  const area = el('textarea', { class: 'visually-hidden' });
  area.value = text;
  document.body.append(area);
  area.select();
  document.execCommand('copy');
  area.remove();
  snackbar(t('ui.copied'));
}

/** Shows how an interrupted operation can be continued. */
export function interrupted(unfinished, { changed, close }) {
  const answers = {};
  const run = async (path, body, question) => {
    if (question && !await confirm(...question)) return;
    try { await api(path, body); path === 'discard' ? close() : changed(); } catch (error) { snackbar(error.message); }
  };
  return el('div', { class: 'stack close' }, banner('warning', t('overview.unfinished', t(`action.${unfinished.kind}`))),
    unfinished.fields.length ? el('div', { class: 'form' }, unfinished.fields.map(field => createField(field, '', value => { answers[field.key] = value; }))) : null,
    el('div', { class: 'row' }, button(t('action.resume'), 'tonal', () => run('resume', answers)),
      unfinished.canRollBack ? button(t('action.rollback'), 'text', () => run('rollback', {}, [t('ui.rollbackQuestion'), t('ui.rollbackText'), t('action.rollback'), true])) : null,
      button(t('ui.discard'), 'text', () => run('discard', {}, [t('ui.discardQuestion'), t('ui.discardText'), t('ui.discard'), true]))));
}
