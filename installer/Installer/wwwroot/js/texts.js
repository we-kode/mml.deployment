const languages = ['en', 'de'];
let texts = {};

/** The current language. */
export let language = languages.includes(localStorage.getItem('language')) ? localStorage.getItem('language') : navigator.language.startsWith('de') ? 'de' : 'en';

/** Loads the texts of a language. */
export async function loadTexts(next = language) {
  const response = await fetch(`/api/texts/${next}`);
  texts = await response.json();
  language = next;
  localStorage.setItem('language', next);
  document.documentElement.lang = next;
}

/** Returns a text with its values. */
export const t = (key, ...values) => (texts[key] ?? key).replace(/\{(\d)\}/g, (match, index) => values[index] ?? match);

/** Returns a text of the data files in the current language. */
export const local = text => text?.[language] ?? text?.en ?? '';

/** Formats a time. */
export const dateTime = value => new Date(value).toLocaleString(language, { dateStyle: 'medium', timeStyle: 'short' });

/** Formats a storage size. */
export const size = bytes => bytes < 1e9 ? `${(bytes / 1e6).toLocaleString(language, { maximumFractionDigits: 1 })} MB` : `${(bytes / 1e9).toLocaleString(language, { maximumFractionDigits: bytes < 1e10 ? 1 : 0 })} GB`;
