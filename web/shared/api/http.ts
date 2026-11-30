/** An error from the server, already turned into words a person can act on. */
export class ApiError extends Error {
  constructor(
    public readonly status: number,
    message: string,
    public readonly fieldErrors: Record<string, string[]> = {},
  ) {
    super(message);
    this.name = 'ApiError';
  }

  /** The first error for a field, if any. */
  field(name: string): string | undefined {
    return this.fieldErrors[name]?.[0];
  }
}

export type TokenSource = () => Promise<string | null>;

/** Headers sent on every request from this page, e.g. X-Support-Pass while support staff use a client's workspace. */
const sharedHeaders = new Map<string, string>();

export function setSharedHeader(name: string, value: string | null): void {
  if (value) sharedHeaders.set(name, value);
  else sharedHeaders.delete(name);
}

interface Problem {
  title?: string;
  detail?: string;
  errors?: Record<string, string[]>;
}

export function messageFor(status: number, problem: Problem | null): string {
  if (problem?.detail) return problem.detail;
  if (problem?.title) return problem.title;
  switch (status) {
    case 401:
      return 'Your session has ended. Sign in again.';
    case 403:
      return "Your account isn't allowed to do this. Ask the Platform Owner for access.";
    case 404:
      return 'That item no longer exists.';
    default:
      return status >= 500
        ? 'The server had a problem. Try again in a moment; if it keeps happening, check the service logs in the Aspire dashboard.'
        : `The request failed (HTTP ${status}).`;
  }
}

export function createHttp(baseUrl: string, getToken: TokenSource) {
  return async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
    const token = await getToken();
    const headers = new Headers(init.headers);
    headers.set('Accept', 'application/json');
    // FormData sets its own multipart Content-Type (with the boundary).
    if (init.body !== undefined && !(init.body instanceof FormData)) headers.set('Content-Type', 'application/json');
    if (token) headers.set('Authorization', `Bearer ${token}`);
    sharedHeaders.forEach((value, name) => headers.set(name, value));

    let response: Response;
    try {
      response = await fetch(`${baseUrl}${path}`, { ...init, headers });
    } catch {
      throw new ApiError(0, "Can't reach the server. Check that the platform is running (the AppHost) and try again.");
    }

    if (response.ok) {
      if (response.status === 204) return undefined as T;
      return (await response.json()) as T;
    }

    let problem: Problem | null = null;
    try {
      problem = (await response.json()) as Problem;
    } catch {
      problem = null;
    }
    throw new ApiError(response.status, messageFor(response.status, problem), problem?.errors ?? {});
  };
}

/** A file the server made: its bytes and the name from Content-Disposition. */
export interface FileDownload { blob: Blob; fileName: string }

/** The filename in a Content-Disposition header (filename*=UTF-8'' first, then filename=), or the fallback. */
export function fileNameFrom(header: string | null, fallback: string): string {
  if (!header) return fallback;
  const star = /filename\*\s*=\s*(?:UTF-8|utf-8)''([^;]+)/.exec(header);
  if (star?.[1]) {
    try {
      return decodeURIComponent(star[1].trim().replace(/^"|"$/g, ''));
    } catch {
      // fall through to the plain name
    }
  }
  const plain = /filename\s*=\s*("([^"]*)"|[^;]+)/.exec(header);
  return (plain?.[2] ?? plain?.[1] ?? fallback).trim() || fallback;
}

/** Like createHttp, for endpoints that answer with a file. Errors (409 "narrow the filters", say) become ApiError as usual. */
export function createDownload(baseUrl: string, getToken: TokenSource) {
  return async function download(path: string, fallbackName: string): Promise<FileDownload> {
    const token = await getToken();
    const headers = new Headers();
    if (token) headers.set('Authorization', `Bearer ${token}`);
    sharedHeaders.forEach((value, name) => headers.set(name, value));
    let response: Response;
    try {
      response = await fetch(`${baseUrl}${path}`, { headers });
    } catch {
      throw new ApiError(0, "Can't reach the server. Check that the platform is running (the AppHost) and try again.");
    }
    if (response.ok) return { blob: await response.blob(), fileName: fileNameFrom(response.headers.get('Content-Disposition'), fallbackName) };
    let problem: Problem | null = null;
    try {
      problem = (await response.json()) as Problem;
    } catch {
      problem = null;
    }
    throw new ApiError(response.status, messageFor(response.status, problem), problem?.errors ?? {});
  };
}

/** Hands a downloaded file to the browser to save. */
export function saveFile(file: FileDownload): void {
  const url = URL.createObjectURL(file.blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = file.fileName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/** "?a=1&b=x" from the values that are set, or "". */
export function queryString(values: Record<string, string | number | boolean | null | undefined>): string {
  const p = new URLSearchParams();
  for (const [k, v] of Object.entries(values)) if (v !== null && v !== undefined && v !== '' && v !== false) p.set(k, String(v));
  const s = p.toString();
  return s ? `?${s}` : '';
}
