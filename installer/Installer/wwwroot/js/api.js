import { language, t } from './texts.js';

/** Thrown when the code has to be entered again. */
export class SessionError extends Error { }

/** Thrown when the tool is not reachable. */
export class OfflineError extends Error { }

/** Sends a request to the tool. */
export async function api(path, body) {
  let response;
  try {
    response = await fetch(`/api/${path}`, {
      method: body === undefined ? 'GET' : 'POST',
      headers: { 'X-Language': language, ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
      body: body === undefined ? undefined : JSON.stringify(body)
    });
  } catch {
    throw new OfflineError();
  }
  if (response.status === 401) throw new SessionError();
  const text = await response.text();
  const json = response.headers.get('Content-Type')?.includes('json');
  const data = text && json ? JSON.parse(text) : null;
  if (!response.ok) throw new Error(data?.error ?? t('error.unexpected', `HTTP ${response.status}`));
  return data;
}
