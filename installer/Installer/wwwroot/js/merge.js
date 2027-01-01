import { el, confirm } from './dom.js';
import { outlined } from './form.js';
import { t } from './texts.js';

/** Reads the changed parts of a unified diff. */
export function parseDiff(diff) {
  const parts = [];
  for (const line of diff.split('\n')) {
    const header = /^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@/.exec(line);
    if (header) parts.push({ start: Number(header[1]), count: Number(header[2] ?? 1), lines: [] });
    else if (parts.length && /^[ +-]/.test(line)) parts.at(-1).lines.push(line);
  }
  return parts;
}

/** Returns the new file, in which the chosen parts have the lines of the current one. */
export function combine(content, parts, mine) {
  const lines = content.split('\n');
  [...parts.keys()].reverse().filter(index => mine.has(index)).forEach(index => {
    const { start, count, lines: changed } = parts[index];
    lines.splice(count ? start - 1 : start, count, ...changed.filter(line => line[0] !== '+').map(line => line.slice(1)));
  });
  return lines.join('\n');
}

/** Lets the admin choose the lines of every difference and edit the result. */
export function mergeField(field, attributes, value, onchange) {
  const parts = parseDiff(field.detail ?? '');
  const mine = new Set([...parts.keys()].filter(index => combine(field.default, parts, new Set([index])) === value));
  let created = value;
  const result = el('textarea', { ...attributes, class: 'body-medium code', rows: '18', spellcheck: 'false', oninput: event => onchange(event.target.value) });
  result.value = value;

  async function choose(index, keep, show) {
    if (result.value !== created && !await confirm(t('ui.overwriteQuestion'), t('ui.overwriteText'), t('ui.discard'), true)) return;
    if (keep) mine.add(index); else mine.delete(index);
    show();
    created = combine(field.default, parts, mine);
    result.value = created;
    onchange(created);
  }

  const differences = parts.map((part, index) => {
    const options = [[false, t('ui.theirs')], [true, t('ui.mine')]].map(([keep, text]) => el('button', { type: 'button', class: 'label-large', onclick: () => choose(index, keep, show) }, text));
    const show = () => options.forEach((option, position) => option.setAttribute('aria-pressed', String(mine.has(index) === (position === 1))));
    show();
    const title = t('ui.lineRange', part.start);
    return el('section', { class: 'difference' }, el('div', { class: 'row' }, el('h4', { class: 'title-small grow' }, title), el('div', { class: 'segments', role: 'group', 'aria-label': title }, options)),
      el('pre', {}, part.lines.map(line => el('span', { class: { '+': 'added', '-': 'removed' }[line[0]] }, `${line}\n`))));
  });
  return [...differences, outlined(result, t('ui.result'))];
}
