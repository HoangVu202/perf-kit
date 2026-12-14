// Thin wrappers over the PerfKit HTTP API. The auth cookie is HttpOnly and same-origin, so fetch sends it by itself;
// every non-GET request must carry `X-PerfKit: 1` (LocalGuard rejects it otherwise).

const POST_HEADERS = { 'Content-Type': 'application/json', 'X-PerfKit': '1' };

/** Error message for a failed response: the server's `{error}` when present, otherwise a generic Vietnamese text. */
async function errorOf(r) {
    try {
        const j = await r.json();
        if (j && typeof j.error === 'string' && j.error) return j.error;
    } catch { /* not JSON */ }
    if (r.status === 401) return 'Phiên đã hết hạn. Mở lại PerfKit bằng đường link in trong cửa sổ dòng lệnh.';
    if (r.status === 403) return 'Yêu cầu bị từ chối (403).';
    return `Lỗi máy chủ (${r.status}).`;
}

async function bodyOf(r) {
    const text = await r.text();
    if (!text) return null;
    try { return JSON.parse(text); } catch { return text; }
}

/** POST `body` as JSON to `path`. Resolves with the parsed response (or null); throws Error(message) on non-2xx. */
export async function post(path, body = {}) {
    let r;
    try {
        r = await fetch(path, { method: 'POST', headers: POST_HEADERS, body: JSON.stringify(body), credentials: 'same-origin' });
    } catch {
        throw new Error('Không kết nối được tới PerfKit server.');
    }
    if (!r.ok) throw new Error(await errorOf(r));
    return bodyOf(r);
}

/**
 * Runs a page command: POST /api/{page}/{action} with `args` as the JSON body. The server answers 202 and the effect
 * arrives later through the state stream. Throws Error(message) with the server's Vietnamese `{error}` on 400/404.
 */
export function cmd(page, action, args = {}) {
    return post(`/api/${encodeURIComponent(page)}/${encodeURIComponent(action)}`, args);
}

/** GET `path` and parse JSON. Throws Error(message) on non-2xx (e.g. /api/browse 400 → its `{error}`). */
export async function get(path) {
    let r;
    try {
        r = await fetch(path, { credentials: 'same-origin', headers: { Accept: 'application/json' } });
    } catch {
        throw new Error('Không kết nối được tới PerfKit server.');
    }
    if (!r.ok) throw new Error(await errorOf(r));
    return r.json();
}

/** Builds a query string from an object, skipping null/undefined/'' values. `qs({a: 1})` → '?a=1'. */
export function qs(params) {
    const p = new URLSearchParams();
    for (const [k, v] of Object.entries(params || {})) if (v != null && v !== '') p.set(k, String(v));
    const s = p.toString();
    return s ? '?' + s : '';
}

/** Tells the server which page is visible so it runs that page's enter/leave hooks (e.g. starts the device monitor). */
export function nav(page) {
    return post('/api/nav', { page });
}

/** Asks the server process to exit. The response is sent before the server stops. */
export function shutdown() {
    return post('/api/shutdown');
}
