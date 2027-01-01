import { el, icon, button, iconButton, docsLink } from './dom.js';
import { mergeField } from './merge.js';
import { t, local } from './texts.js';

/** Whether all conditions, which depend on other answers, match. Other conditions are checked by the server. */
export const isVisible = (field, answers) => (field.when ?? []).every(condition => {
  const answer = /^\{answer:([^}]+)\}$/.exec(condition.value);
  if (!answer) return true;
  const value = answers[answer[1]] ?? '';
  return (condition.is ?? value) === value && condition.not !== value;
});

const links = field => [local(field.help), field.help && field.docs ? ' ' : '', docsLink(field.docs)];

/** Creates the outlined box of a control. The label rests inside of an empty control and moves into its border otherwise. */
export function outlined(control, label, ...extras) {
  if (control.tagName !== 'SELECT') control.setAttribute('placeholder', ' ');
  return el('div', { class: `box ${control.tagName.toLowerCase()}` }, control, el('label', { for: control.id, class: 'body-large' }, label),
    el('fieldset', { 'aria-hidden': 'true' }, el('legend', {}, el('span', { class: 'body-small' }, label))), ...extras);
}

function choices(field, id, label, value, onchange, error) {
  return el('fieldset', { id, class: 'field choices', 'aria-describedby': `${id}-help ${id}-error` }, el('legend', { class: 'title-small' }, label),
    el('p', { id: `${id}-help`, class: 'body-medium muted' }, ...links(field)),
    el('div', { class: 'list' }, field.options.map(option => el('label', { class: 'choice' },
      el('input', { type: 'radio', id: `${id}-${option.value}`, name: id, class: 'radio', value: option.value, checked: option.value === value, onchange: () => onchange(option.value) }),
      el('span', { class: 'grow' }, el('span', { class: 'body-large' }, local(option.label)), option.help ? el('span', { class: 'body-medium muted' }, local(option.help)) : null)))), error);
}

function checkbox(field, attributes, label, value, onchange, error) {
  return el('div', { class: 'field' }, el('div', { class: 'check-row' },
    el('input', { ...attributes, type: 'checkbox', class: 'checkbox', required: field.required, checked: value === field.on, onchange: event => onchange(event.target.checked ? field.on : field.off) }),
    el('div', { class: 'grow' }, el('label', { for: attributes.id, class: 'body-large' }, label), el('p', { id: `${attributes.id}-help`, class: 'body-small muted' }, ...links(field)))), error);
}

function select(field, attributes, value, onchange) {
  return el('select', { ...attributes, class: 'body-large', required: field.required, onchange: event => onchange(event.target.value) },
    field.options.some(option => option.value === value) ? null : el('option', { value: '', selected: true }),
    ...field.options.map(option => el('option', { value: option.value, selected: option.value === value }, local(option.label))));
}

function documentField(field, attributes, value, onchange) {
  const control = el('textarea', { ...attributes, class: field.targets?.length ? 'body-medium code' : 'body-large', rows: field.targets?.length && value ? '16' : '6', oninput: event => onchange(event.target.value) });
  control.value = value;
  const file = el('input', { type: 'file', accept: '.html,.htm,.txt', hidden: true, onchange: async () => {
    if (!file.files[0]) return;
    control.value = await file.files[0].text();
    file.value = '';
    onchange(control.value);
  } });
  return [control, iconButton('upload', t('ui.chooseFile'), () => file.click()), file];
}

function input(field, attributes, value, onchange) {
  const password = field.type === 'password';
  const number = field.type === 'number' || field.type === 'port';
  const control = el('input', { ...attributes, class: 'body-large', type: password ? 'password' : 'text', inputmode: number ? 'numeric' : undefined, autocomplete: password ? 'new-password' : 'off', autocapitalize: 'none', spellcheck: 'false', required: field.required, oninput: event => onchange(event.target.value) });
  control.value = value;
  if (!password) return [control];
  const toggle = iconButton('visibility', t('ui.showPassword'), () => {
    const hidden = control.type === 'password';
    control.type = hidden ? 'text' : 'password';
    toggle.firstChild.textContent = hidden ? 'visibility_off' : 'visibility';
    toggle.setAttribute('aria-label', t(hidden ? 'ui.hidePassword' : 'ui.showPassword'));
  });
  return [control, toggle];
}

/** Creates the control of a field. */
export function createField(field, value, onchange) {
  const id = `field-${field.key.replace(/[^\w-]/g, '-')}`;
  const label = local(field.label) + (field.required ? ' *' : '');
  if (field.type === 'info') {
    return el('div', { class: 'info' }, icon('info'), el('div', { class: 'grow' }, el('p', { class: 'title-small' }, local(field.label)), el('p', { class: 'body-medium' }, ...links(field))));
  }

  if (field.locked) {
    return el('div', { class: 'readonly' }, icon('lock', 'small'), el('div', { class: 'grow' }, el('p', { class: 'body-small muted' }, `${label} (${t('ui.locked')})`), el('p', { class: 'body-large' }, value), el('p', { class: 'body-small muted' }, ...links(field))));
  }

  const error = el('p', { id: `${id}-error`, class: 'support error body-small', hidden: true });
  const attributes = { id, 'aria-describedby': `${id}-help ${id}-error` };
  let element;
  if (field.type === 'bool') element = checkbox(field, attributes, label, value, onchange, error);
  else if (field.type === 'choice' && field.options.some(option => option.help)) element = choices(field, id, label, value, onchange, error);
  else if (field.type === 'merge') {
    element = el('div', { class: 'field merge' }, el('p', { class: 'title-small' }, label), el('p', { id: `${id}-help`, class: 'body-medium muted' }, ...links(field)), ...mergeField(field, attributes, value, onchange), error);
  } else {
    const controls = field.type === 'choice' ? [select(field, attributes, value, onchange), icon('expand_more')] : field.type === 'document' ? documentField(field, attributes, value, onchange) : input(field, attributes, value, onchange);
    element = el('div', { class: 'field' }, outlined(controls[0], label, ...controls.slice(1)), el('p', { id: `${id}-help`, class: 'support body-small' }, ...links(field)), error,
      field.detail && value !== 'edit' ? el('details', {}, el('summary', { class: 'label-large' }, t('ui.difference')), el('pre', {}, field.detail)) : null);
  }

  element.showError = text => {
    element.classList.toggle('invalid', !!text);
    (element.querySelector(`#${id}`) ?? element).setAttribute('aria-invalid', String(!!text));
    error.hidden = !text;
    error.replaceChildren(...(text ? [icon('error'), el('span', {}, text)] : []));
  };
  return element;
}

/** Creates the controls of all fields, those of a section below its heading. */
export function createFields(fields, create) {
  const sections = new Map();
  for (const field of fields) {
    const name = local(field.section);
    sections.set(name, [...(sections.get(name) ?? []), field]);
  }
  const example = field => field.example ? el('div', { class: 'stack close' }, create(field), el('p', { class: 'body-small muted' }, t('ui.example')), el('pre', {}, field.example)) : create(field);
  return [...sections].map(([name, entries]) => name ? el('section', { class: 'stack' }, el('h3', { class: 'title-small section-title' }, name), ...entries.map(example)) : entries.map(example)).flat();
}

/** Asks for the files of a certificate and returns them as text, or null. */
export function askCertificate(send) {
  return new Promise(resolve => {
    const chosen = {};
    const error = el('p', { class: 'support error body-small', role: 'alert', hidden: true });
    const close = value => { dialog.close(); dialog.remove(); resolve(value); };
    const upload = button(t('ui.upload'), 'filled', async () => {
      upload.disabled = true;
      try { close(await send({ certificate: await chosen.certificate.text(), key: await chosen.key.text() })); } catch (reason) {
        error.hidden = false;
        error.replaceChildren(icon('error'), el('span', {}, reason.message));
        upload.disabled = false;
      }
    }, { disabled: true });
    const row = (key, label, accept) => {
      const name = el('span', { class: 'body-medium muted' }, '–');
      const file = el('input', { type: 'file', accept, hidden: true, onchange: () => {
        chosen[key] = file.files[0] ?? chosen[key];
        name.textContent = chosen[key]?.name ?? '–';
        error.hidden = true;
        upload.disabled = !chosen.certificate || !chosen.key;
      } });
      return el('li', {}, el('div', { class: 'grow' }, el('span', { class: 'body-large' }, label), name), button(t('ui.chooseFile'), 'text', () => file.click()), file);
    };
    const dialog = el('dialog', { 'aria-labelledby': 'dialog-title', 'aria-describedby': 'dialog-text', oncancel: event => { event.preventDefault(); close(null); } },
      el('h2', { id: 'dialog-title', class: 'headline-small' }, t('ui.uploadCertificate')), el('p', { id: 'dialog-text', class: 'body-medium' }, t('ui.uploadText')),
      el('ul', { class: 'list raised' }, row('certificate', t('ui.certificateFile'), '.crt,.pem,.cer'), row('key', t('ui.keyFile'), '.key,.pem')), error,
      el('div', { class: 'row end' }, button(t('ui.cancel'), 'text', () => close(null)), upload));
    document.body.append(dialog);
    dialog.showModal();
  });
}
