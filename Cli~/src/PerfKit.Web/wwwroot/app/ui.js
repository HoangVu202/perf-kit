// Tiny DOM helpers. Rule: server data only ever reaches the DOM through textContent / attributes, never innerHTML.

/**
 * Creates an element. `attrs` keys:
 *  - `class` (string or array), `style` (string or object; values may be CSS vars), `dataset` (object)
 *  - `on<Event>` functions → addEventListener (e.g. `onClick`, `onInput`)
 *  - `text` → textContent
 *  - properties that must be set as properties: value, checked, disabled, hidden, selected, indeterminate, title
 *  - anything else → setAttribute (null/false skips it, true sets "")
 * Children: strings/numbers become text nodes, Nodes are appended, arrays are flattened, null/undefined/false skipped.
 */
export function h(tag, attrs, ...children) {
    const el = document.createElement(tag);
    if (attrs) applyAttrs(el, attrs);
    append(el, children);
    return el;
}

const PROPS = new Set(['value', 'checked', 'disabled', 'hidden', 'selected', 'indeterminate', 'title', 'type', 'placeholder']);

function applyAttrs(el, attrs) {
    for (const [k, v] of Object.entries(attrs)) {
        if (v == null) continue;
        if (k === 'class') el.className = Array.isArray(v) ? v.filter(Boolean).join(' ') : v;
        else if (k === 'style') {
            if (typeof v === 'string') el.style.cssText = v;
            else for (const [p, sv] of Object.entries(v)) if (sv != null) el.style.setProperty(p.replace(/[A-Z]/g, c => '-' + c.toLowerCase()), String(sv));
        }
        else if (k === 'dataset') Object.assign(el.dataset, v);
        else if (k === 'text') el.textContent = String(v);
        else if (k.length > 2 && k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2).toLowerCase(), v);
        else if (PROPS.has(k)) el[k] = v;
        else if (v === false) continue;
        else el.setAttribute(k, v === true ? '' : String(v));
    }
}

/** Appends children with the same rules as h(). Returns `el`. */
export function append(el, children) {
    for (const c of children) {
        if (c == null || c === false) continue;
        if (Array.isArray(c)) append(el, c);
        else if (c instanceof Node) el.appendChild(c);
        else el.appendChild(document.createTextNode(String(c)));
    }
    return el;
}

/** Replaces all children of `el` (same child rules as h()). */
export function clear(el, ...children) {
    el.replaceChildren();
    return append(el, children);
}

/** Sets textContent only when it changed (avoids needless layout and keeps text selection stable). */
export function setText(el, value) {
    const s = value == null ? '' : String(value);
    if (el.textContent !== s) el.textContent = s;
    return el;
}

/** Shows or hides `el` via the hidden attribute. */
export function show(el, visible) {
    el.hidden = !visible;
    return el;
}

/** Formats a number with fixed digits, '—' for null/NaN. */
export function fmtNum(v, digits = 0) {
    if (v == null || Number.isNaN(Number(v))) return '—';
    return Number(v).toFixed(digits);
}

/** Formats a byte count as KB/MB/GB ('—' for null). */
export function fmtBytes(v) {
    if (v == null || Number.isNaN(Number(v))) return '—';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    let n = Number(v), i = 0;
    while (Math.abs(n) >= 1024 && i < units.length - 1) { n /= 1024; i++; }
    return (i === 0 ? n.toFixed(0) : n.toFixed(n >= 100 ? 0 : 1)) + ' ' + units[i];
}

/**
 * A thin-bordered button. `kind`: 'default' | 'primary' | 'danger' | 'ghost'. When onClick returns a promise the
 * button is disabled until it settles, and a rejection is shown as an error toast (so callers can just
 * `button('Làm mới', () => cmd('sessions', 'refresh'))`).
 */
export function button(label, onClick, { kind = 'default', disabled = false, small = false, title = null } = {}) {
    const b = h('button', {
        type: 'button',
        class: ['btn', kind !== 'default' && kind, small && 'small'],
        disabled, title,
    }, label);
    if (onClick) b.addEventListener('click', async e => {
        if (b.classList.contains('busy')) return;
        let r;
        try { r = onClick(e); } catch (err) { toast(err.message || String(err), 'error'); return; }
        if (r && typeof r.then === 'function') {
            const was = b.disabled;
            b.disabled = true;
            b.classList.add('busy');
            try { await r; } catch (err) { toast(err.message || String(err), 'error'); }
            finally { b.classList.remove('busy'); b.disabled = was; }
        }
    });
    return b;
}

/**
 * Buttons whose enabled state follows the latest page state. `add(label, onClick, when, opts)` creates a button that
 * is enabled while `when(state)` is true; `sync(state)` re-applies every rule (call it on each state push).
 * button() restores its own disabled flag when a click's promise settles, so the rules are re-applied after that.
 */
export function gatedButtons() {
    const list = [];
    let last = null;
    function sync(state) {
        if (state !== undefined) last = state;
        for (const { b, when } of list) {
            if (b.classList.contains('busy')) continue;
            let on = false;
            try { on = !!(last && when(last)); } catch { on = false; }
            b.disabled = !on;
        }
    }
    function add(label, onClick, when, opts) {
        const b = button(label, e => {
            const r = onClick(e);
            if (r && typeof r.then === 'function') return r.finally(() => setTimeout(() => sync(), 0));
            setTimeout(() => sync(), 0);
            return r;
        }, opts);
        list.push({ b, when });
        b.disabled = true;
        return b;
    }
    return { add, sync };
}

/** Runs an async action and shows a toast on failure. Returns the action's result, or undefined when it failed. */
export async function attempt(fn) {
    try { return await fn(); } catch (err) { toast(err.message || String(err), 'error'); return undefined; }
}

/** A labelled form field: small uppercase label above `input`, optional muted hint below. */
export function field(label, input, { hint = null } = {}) {
    return h('label', { class: 'field' }, h('span', { class: 'label' }, label), input, hint && h('span', { class: 'hint' }, hint));
}

/** A text input with the shared style. `onInput(value)` fires on every keystroke. */
export function input({ value = '', placeholder = '', type = 'text', onInput = null, onEnter = null, attrs = {} } = {}) {
    const el = h('input', { class: 'input', type, value, placeholder, ...attrs });
    if (onInput) el.addEventListener('input', () => onInput(el.value));
    if (onEnter) el.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); onEnter(el.value); } });
    return el;
}

/**
 * A rounded surface card. `title` (string, Node or null) is shown as a small uppercase label; pass `{actions}` as
 * the first body item to put buttons on the right of the header: card('CPU', {actions: [btn]}, chartEl).
 */
export function card(title, ...body) {
    let actions = null;
    if (body.length && body[0] && !(body[0] instanceof Node) && !Array.isArray(body[0]) && typeof body[0] === 'object') {
        actions = body.shift().actions || null;
    }
    const head = (title != null || actions)
        ? h('div', { class: 'card-head' }, h('div', { class: 'label' }, title), actions)
        : null;
    return h('section', { class: 'card' }, head, ...body);
}

/** A big monospace number with a muted uppercase label. `accent`: 'teal' | 'blue' | 'violet' | 'amber'. */
export function metric(label, value, { unit = null, accent = 'teal' } = {}) {
    const num = h('span', { class: 'num' }, value);
    const u = h('span', { class: 'unit' }, unit);
    const el = h('div', { class: 'metric' }, h('div', { class: 'label' }, label), h('div', { class: ['big-num', 'accent-' + accent] }, num, u));
    /** Updates the value (and unit) in place. */
    el.set = (v, newUnit) => { setText(num, v); if (newUnit !== undefined) setText(u, newUnit); };
    return el;
}

/** A coloured status dot. `kind`: 'ok' | 'warn' | 'danger' | 'info' | 'busy' | 'muted'. */
export function statusDot(kind = 'muted') {
    const el = h('span', { class: ['dot', kind] });
    el.setKind = k => { el.className = 'dot ' + (k || 'muted'); };
    return el;
}

let toastHost = null;

/** A transient message in the bottom-right corner. `kind`: 'info' | 'ok' | 'warn' | 'error'. */
export function toast(message, kind = 'info', ms = 5000) {
    if (!toastHost || !toastHost.isConnected) {
        toastHost = h('div', { class: 'toasts', role: 'status', 'aria-live': 'polite' });
        document.body.appendChild(toastHost);
    }
    const el = h('div', { class: ['toast', kind] }, String(message));
    toastHost.appendChild(el);
    setTimeout(() => el.remove(), kind === 'error' ? Math.max(ms, 8000) : ms);
    el.addEventListener('click', () => el.remove());
    return el;
}

/**
 * Opens a modal dialog. Returns `{ el, body, close }`. `onClose` runs once, whether closed by code, Escape or a click
 * on the backdrop. `footer` is an array of nodes (usually buttons).
 */
export function modal({ title, body = [], footer = [], onClose = null, width = null }) {
    const bodyEl = h('div', { class: 'modal-body' }, body);
    const box = h('div', { class: 'modal', role: 'dialog', 'aria-modal': 'true', style: width ? { width } : null },
        h('div', { class: 'modal-head' }, title), bodyEl, h('div', { class: 'modal-foot' }, footer));
    const backdrop = h('div', { class: 'modal-backdrop' }, box);
    let closed = false;
    const onKey = e => { if (e.key === 'Escape') { e.stopPropagation(); close(); } };
    function close() {
        if (closed) return;
        closed = true;
        document.removeEventListener('keydown', onKey, true);
        backdrop.remove();
        if (onClose) onClose();
    }
    backdrop.addEventListener('mousedown', e => { if (e.target === backdrop) close(); });
    document.addEventListener('keydown', onKey, true);
    document.body.appendChild(backdrop);
    return { el: box, body: bodyEl, close };
}

/**
 * Keyed list reconciliation ("bindRow"): keeps one DOM node per key inside `container`, in `items` order.
 *  - `create(item)` builds the node for a new key; `update(node, item)` refreshes an existing (or just created) one.
 *  - Nodes whose key disappeared are removed. Existing nodes are reused, so focus, hover and inputs survive updates.
 * Returns the Map key → node.
 */
export function keyedList(container, items, keyOf, create, update) {
    const old = container.__keyed || new Map();
    const next = new Map();
    let last = null;
    for (const item of items) {
        const key = String(keyOf(item));
        if (next.has(key)) continue; // duplicate key: first one wins
        let node = old.get(key);
        if (!node) node = create(item);
        if (update) update(node, item);
        next.set(key, node);
        const ref = last ? last.nextSibling : container.firstChild;
        // Only move when out of place: re-inserting a node in the same spot would still drop its focus.
        if (ref !== node) container.insertBefore(node, ref);
        last = node;
    }
    // Everything after the last placed node is stale (removed keys, placeholder rows).
    let rest;
    while ((rest = last ? last.nextSibling : container.firstChild)) rest.remove();
    container.__keyed = next;
    return next;
}
