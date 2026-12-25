export interface ApiErrorPayload {
  error: string;
  message: string;
}

export class ApiClientError extends Error {
  status: number;
  code: string;

  constructor(status: number, code: string, message: string) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

export async function apiRequest<T>(
  path: string,
  options?: RequestInit & { idempotencyKey?: string },
): Promise<T> {
  const headers = new Headers(options?.headers);
  if (options?.body && !(options.body instanceof FormData) && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }
  if (options?.idempotencyKey) {
    headers.set('Idempotency-Key', options.idempotencyKey);
  }

  const response = await fetch(path, {
    ...options,
    headers,
    credentials: 'include',
  });

  if (!response.ok) {
    let payload: ApiErrorPayload = { error: 'REQUEST_FAILED', message: `HTTP ${response.status}` };
    try {
      payload = (await response.json()) as ApiErrorPayload;
    } catch {
      // keep fallback payload
    }
    throw new ApiClientError(response.status, payload.error, payload.message);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return (await response.json()) as T;
}

export interface PagedResponse<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
}

export async function apiRequestPaged<T>(path: string, options?: RequestInit): Promise<PagedResponse<T>> {
  const headers = new Headers(options?.headers);
  const response = await fetch(path, {
    ...options,
    headers,
    credentials: 'include',
  });

  if (!response.ok) {
    let payload: ApiErrorPayload = { error: 'REQUEST_FAILED', message: `HTTP ${response.status}` };
    try {
      payload = (await response.json()) as ApiErrorPayload;
    } catch {
      // keep fallback payload
    }
    throw new ApiClientError(response.status, payload.error, payload.message);
  }

  const items = (await response.json()) as T[];
  const totalCount = Number(response.headers.get('X-Total-Count') ?? items.length);
  const page = Number(response.headers.get('X-Page') ?? 1);
  const pageSize = Number(response.headers.get('X-Page-Size') ?? (items.length || 25));
  return { items, totalCount, page, pageSize };
}

export function formatPhp(amount: number): string {
  return new Intl.NumberFormat('en-PH', {
    style: 'currency',
    currency: 'PHP',
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  }).format(amount);
}

/**
 * Generates an RFC 4122 v4 UUID safely on both HTTPS and non-HTTPS local office LAN origins
 * (where crypto.randomUUID is unavailable in Chromium/Firefox/Safari).
 */
export function createIdempotencyKey(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }

  const bytes = new Uint8Array(16);
  if (typeof crypto !== 'undefined' && typeof crypto.getRandomValues === 'function') {
    crypto.getRandomValues(bytes);
  } else {
    for (let i = 0; i < 16; i += 1) {
      bytes[i] = Math.floor(Math.random() * 256);
    }
  }

  bytes[6] = ((bytes[6] ?? 0) & 0x0f) | 0x40;
  bytes[8] = ((bytes[8] ?? 0) & 0x3f) | 0x80;

  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

/**
 * Returns today's business date (YYYY-MM-DD) strictly in Asia/Manila time (never UTC).
 */
export function getManilaBusinessDate(): string {
  return new Intl.DateTimeFormat('en-CA', {
    timeZone: 'Asia/Manila',
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  }).format(new Date());
}

function extractDownloadFilename(response: Response, fallbackFilename: string): string {
  const disposition = response.headers.get('Content-Disposition') ?? '';
  const utf8Match = /filename\*=UTF-8''([^;]+)/i.exec(disposition);
  if (utf8Match?.[1]) {
    try {
      return decodeURIComponent(utf8Match[1].trim().replace(/^["']|["']$/g, ''));
    } catch {
      return utf8Match[1].trim().replace(/^["']|["']$/g, '');
    }
  }
  const plainMatch = /filename="?([^";]+)"?/i.exec(disposition);
  if (plainMatch?.[1]) {
    return plainMatch[1].trim();
  }
  return fallbackFilename;
}

function triggerBlobDownload(blob: Blob, filename: string): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  a.rel = 'noopener noreferrer';
  document.body.appendChild(a);
  a.click();
  a.remove();
  window.setTimeout(() => URL.revokeObjectURL(url), 60_000);
}

/**
 * Fetches a DB-bound PDF via GET (e.g. Member SOA, Loan Disclosure, Trial Balance) using HttpOnly cookies
 * and triggers a clean in-place file download without opening a blank white popup tab.
 */
export async function downloadPdfBlob(path: string, fallbackFilename: string): Promise<string> {
  const response = await fetch(path, {
    method: 'GET',
    credentials: 'include',
  });

  if (!response.ok) {
    let payload: ApiErrorPayload = { error: 'PDF_GENERATION_FAILED', message: `HTTP ${response.status}` };
    try {
      payload = (await response.json()) as ApiErrorPayload;
    } catch {
      // keep fallback
    }
    throw new ApiClientError(response.status, payload.error, payload.message);
  }

  const blob = await response.blob();
  const filename = extractDownloadFilename(response, fallbackFilename);
  triggerBlobDownload(blob, filename);
  return filename;
}

/**
 * Fetches a DB-bound PDF via POST (e.g. Payment Slip or Cash Voucher) using HttpOnly cookies
 * and triggers a clean in-place file download without opening a blank white popup tab.
 */
export async function openPostPdfBlob(
  path: string,
  body: unknown,
  fallbackFilename: string,
): Promise<string> {
  const response = await fetch(path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    credentials: 'include',
    body: JSON.stringify(body),
  });

  if (!response.ok) {
    let payload: ApiErrorPayload = { error: 'PDF_GENERATION_FAILED', message: `HTTP ${response.status}` };
    try {
      payload = (await response.json()) as ApiErrorPayload;
    } catch {
      // keep fallback
    }
    throw new ApiClientError(response.status, payload.error, payload.message);
  }

  const blob = await response.blob();
  const filename = extractDownloadFilename(response, fallbackFilename);
  triggerBlobDownload(blob, filename);
  return filename;
}
