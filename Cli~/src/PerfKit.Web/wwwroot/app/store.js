// Client-side mirror of the server's page projections, fed by the SSE stream at /api/events.
// The server sends a full snapshot of every page on (re)connect, then one `state` frame per changed page; the store
// simply overwrites `state[page]` each time, so there is nothing to reconcile after a reconnect.

/** Latest data per page key: devices, sessions, compare, memory, settings, claude, app. */
export const state = {};

const subscribers = new Map(); // page → Set<fn>
let source = null;
let handlers = { onNav: null, onConnection: null };
let connected = false;

/**
 * Calls `fn(data, page)` whenever `state[page]` changes, and once right away if the page already has data.
 * Returns an unsubscribe function. Subscriber errors are logged and never break other subscribers.
 */
export function subscribe(page, fn) {
    let set = subscribers.get(page);
    if (!set) subscribers.set(page, set = new Set());
    set.add(fn);
    if (page in state) call(fn, state[page], page);
    return () => { set.delete(fn); };
}

function call(fn, data, page) {
    try { fn(data, page); } catch (e) { console.error('[store] subscriber failed for', page, e); }
}

function notify(page) {
    const set = subscribers.get(page);
    if (!set) return;
    for (const fn of [...set]) call(fn, state[page], page);
}

/** True while the event stream is open. */
export function isConnected() { return connected; }

function setConnected(value) {
    if (connected === value) return;
    connected = value;
    if (handlers.onConnection) handlers.onConnection(value);
}

/**
 * Opens the EventSource. `onNav(page)` is called for server-initiated navigation (`event: nav`);
 * `onConnection(isConnected)` drives the "Mất kết nối…" status-bar message. EventSource reconnects on its own.
 */
export function connect({ onNav, onConnection } = {}) {
    handlers = { onNav: onNav || null, onConnection: onConnection || null };
    if (source) source.close();
    source = new EventSource('/api/events');
    source.addEventListener('open', () => setConnected(true));
    source.addEventListener('error', () => setConnected(false));
    source.addEventListener('state', e => {
        let msg;
        try { msg = JSON.parse(e.data); } catch { return; }
        if (!msg || typeof msg.page !== 'string') return;
        setConnected(true);
        state[msg.page] = msg.data;
        notify(msg.page);
    });
    source.addEventListener('nav', e => {
        let msg;
        try { msg = JSON.parse(e.data); } catch { return; }
        if (msg && typeof msg.page === 'string' && handlers.onNav) handlers.onNav(msg.page);
    });
}

/** Closes the stream for good (used after shutdown so the browser stops retrying). */
export function disconnect() {
    if (source) { source.close(); source = null; }
}
