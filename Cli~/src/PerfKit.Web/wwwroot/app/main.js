// PerfKit Web shell: layout, hash router, status bar, theme toggle and the Claude drawer frame.
//
// Page module contract (pages/*.js):
//   export function mount(el, ctx) { …; return unmount; }
//   - `el` is an empty <div class="page"> owned by the page until unmount; build the page inside it.
//   - `ctx` = { page, title, state, subscribe, cmd, get, go }
//       page/title  this page's key ('devices', …) and its Vietnamese title
//       state       live store object (state.devices, state.app, …) — read only
//       subscribe   subscribe(pageKey, fn) → unsubscribe; fn(data) runs now if data exists, then on every update
//       cmd         cmd(page, action, args) → POST /api/{page}/{action}; throws Error(server's Vietnamese message)
//       get         get(path) → parsed JSON (e.g. '/api/hoststats' + qs({serial, minutes}))
//       go          go(pageKey) navigates to another page
//   - `unmount()` must undo everything mount did outside `el`: unsubscribe, clear timers, remove listeners.
//     The router empties `el` itself afterwards.
//   - Shared helpers: ui.js (h, button, field, card, metric, statusDot, toast, modal, keyedList, setText…),
//     table.js (dataTable), chart.js (lineChart), folderPicker.js (pickPath), api.js (cmd, get, qs).
//   - Never put server data into innerHTML; ui.js helpers only use textContent.
//
// Routing: '#/devices', '#/sessions', '#/compare', '#/memory', '#/settings'; unknown or empty → devices.
// Every page change POSTs /api/nav so the server runs the page's enter/leave hooks (the Devices monitor only starts
// after that). Server-initiated navigation (`event: nav`, e.g. "So sánh" chosen from Sessions) switches the view
// without posting back, because the server already ran the hooks.

import * as api from './api.js';
import { state, subscribe, connect, disconnect } from './store.js';
import { h, button, statusDot, toast, setText, show, attempt } from './ui.js';
import * as devicesPage from './pages/devices.js';
import * as sessionsPage from './pages/sessions.js';
import * as comparePage from './pages/compare.js';
import * as memoryPage from './pages/memory.js';
import * as settingsPage from './pages/settings.js';
import { mountClaudeDrawer } from './claude.js';

/** Nav order and page modules. */
const PAGES = [
    { key: 'devices', title: 'Thiết bị', module: devicesPage },
    { key: 'sessions', title: 'Sessions', module: sessionsPage },
    { key: 'compare', title: 'So sánh', module: comparePage },
    { key: 'memory', title: 'Memory', module: memoryPage },
    { key: 'settings', title: 'Cài đặt', module: settingsPage },
];
const DEFAULT_PAGE = 'devices';
const LABELS = { devices: 'Thiết bị', sessions: 'Sessions', compare: 'So sánh', memory: 'Memory', settings: 'Cài đặt', claude: 'Claude' };
const THEME_KEY = 'perfkit.theme';

const pageOf = key => PAGES.find(p => p.key === key) || null;

// ---------- Layout ----------

const navLinks = new Map(); // key → { a, dot }
const nav = h('nav', { class: 'sidenav', 'aria-label': 'Điều hướng' },
    h('div', { class: 'brand' }, h('span', { class: 'brand-mark' }), 'PerfKit'),
    PAGES.map(p => {
        const dot = show(statusDot('busy'), false);
        dot.title = 'Đang chạy';
        const a = h('a', { class: 'nav-link', href: '#/' + p.key }, h('span', { class: 'nav-label' }, p.title), dot);
        navLinks.set(p.key, { a, dot });
        return a;
    }));
const content = h('main', { class: 'content' });

// Claude drawer: claude.js builds its contents and shows it while state.claude.isOpen.
const drawer = h('aside', { class: 'drawer', hidden: true, 'aria-label': 'Claude' });

const connDot = statusDot('warn');
const connText = h('span', null, 'Đang kết nối…');
const devicesText = h('span', null, '—');
const busyItem = h('span', { class: 'sb-item', hidden: true }, statusDot('busy'), h('span', { class: 'busy-text' }));
const portText = h('span', { class: 'mono' });
const themeBtn = button('', toggleTheme, { kind: 'ghost', small: true });
const shutdownBtn = button('Tắt server', shutdownServer, { kind: 'danger', small: true });
const statusbar = h('footer', { class: 'statusbar' },
    h('span', { class: 'sb-item' }, connDot, connText),
    h('span', { class: 'sb-item' }, devicesText),
    busyItem,
    h('span', { class: 'sb-spacer' }),
    h('span', { class: 'sb-item' }, portText),
    themeBtn,
    shutdownBtn);

document.getElementById('app').replaceChildren(h('div', { class: 'shell' }, nav, content, drawer, statusbar));

// ---------- Theme ----------

function currentTheme() {
    return document.documentElement.dataset.theme === 'light' ? 'light' : 'dark';
}
function applyTheme(theme) {
    if (theme === 'light') document.documentElement.dataset.theme = 'light';
    else delete document.documentElement.dataset.theme;
    setText(themeBtn, theme === 'light' ? 'Giao diện tối' : 'Giao diện sáng');
}
function toggleTheme() {
    const next = currentTheme() === 'light' ? 'dark' : 'light';
    try { localStorage.setItem(THEME_KEY, next); } catch { /* private mode */ }
    applyTheme(next);
}
applyTheme(currentTheme());

// ---------- Router ----------

let current = null; // { key, unmount }

const ctxFor = p => ({ page: p.key, title: p.title, state, subscribe, cmd: api.cmd, get: api.get, go });

function keyFromHash() {
    const m = /^#\/([\w-]+)/.exec(location.hash);
    return m && pageOf(m[1]) ? m[1] : DEFAULT_PAGE;
}

/** Shows `key`. `notify` posts /api/nav (false for server-initiated navigation). */
function showPage(key, { notify = true } = {}) {
    const p = pageOf(key) || pageOf(DEFAULT_PAGE);
    if (current && current.key === p.key) return;
    if (current && current.unmount) {
        try { current.unmount(); } catch (e) { console.error('[router] unmount failed', e); }
    }
    const el = h('div', { class: 'page page-' + p.key });
    content.replaceChildren(el);
    content.scrollTop = 0;
    let unmount = null;
    try {
        unmount = p.module.mount(el, ctxFor(p)) || null;
    } catch (e) {
        console.error('[router] mount failed', e);
        el.replaceChildren(h('p', { class: 'text-danger' }, 'Không hiển thị được trang: ' + (e.message || e)));
    }
    current = { key: p.key, unmount };
    for (const [k, { a }] of navLinks) {
        a.classList.toggle('active', k === p.key);
        if (k === p.key) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current');
    }
    document.title = p.title + ' · PerfKit';
    if (notify) postNav(p.key, true);
}

// Another tab on a different page may have moved the server's "current page" (it runs the enter/leave hooks), so this
// tab re-posts its page when it becomes visible, gets focus, or its event stream reconnects. Posts within 500 ms of
// the previous one for the same page are skipped (visibilitychange and focus usually fire together).
let lastNav = { key: null, at: 0 };
function postNav(key, force = false) {
    const now = Date.now();
    if (!force && lastNav.key === key && now - lastNav.at < 500) return;
    lastNav = { key, at: now };
    attempt(() => api.nav(key));
}
function repostCurrentNav() {
    if (current) postNav(current.key);
}
document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') repostCurrentNav();
});
window.addEventListener('focus', repostCurrentNav);

/** Navigates to `key` (updates the hash; the hashchange handler does the rest). */
function go(key) {
    if (!pageOf(key)) return;
    if (location.hash === '#/' + key) showPage(key);
    else location.hash = '#/' + key;
}

window.addEventListener('hashchange', () => showPage(keyFromHash()));

function onServerNav(key) {
    if (!pageOf(key) || (current && current.key === key)) return;
    history.pushState(null, '', '#/' + key); // no hashchange event, so no second /api/nav
    showPage(key, { notify: false });
}

// ---------- Status bar ----------

let wasDisconnected = false;
function onConnection(ok) {
    if (ok && wasDisconnected) repostCurrentNav(); // stream reconnected after an error
    wasDisconnected = !ok;
    connDot.setKind(ok ? 'ok' : 'danger');
    setText(connText, ok ? 'Đã kết nối' : 'Mất kết nối tới PerfKit, đang thử lại…');
    connText.classList.toggle('sb-alert', !ok);
}

subscribe('devices', d => {
    const n = d && Array.isArray(d.devices) ? d.devices.length : 0;
    setText(devicesText, n === 0 ? 'Không có thiết bị' : `${n} thiết bị kết nối`);
});

subscribe('app', a => {
    const busy = a && Array.isArray(a.busyPages) ? a.busyPages : [];
    show(busyItem, busy.length > 0);
    setText(busyItem.querySelector('.busy-text'), 'Đang chạy: ' + busy.map(k => LABELS[k] || k).join(', '));
    for (const [k, { dot }] of navLinks) show(dot, busy.includes(k));
    setText(portText, a && a.port ? 'Cổng ' + a.port : '');
});

// ---------- Claude drawer ----------

mountClaudeDrawer(drawer, { subscribe, cmd: api.cmd });

// ---------- Shutdown ----------

async function shutdownServer() {
    if (!confirm('Tắt PerfKit server? Các việc đang chạy sẽ bị huỷ.')) return;
    await api.shutdown();
    disconnect();
    document.body.appendChild(h('div', { class: 'ended' },
        h('div', null, 'PerfKit server đã tắt.'),
        h('div', { class: 'muted' }, 'Có thể đóng tab này. Chạy lại PerfKit để mở lại.')));
}

// ---------- Start ----------

window.addEventListener('unhandledrejection', e => {
    const r = e.reason;
    toast(r && r.message ? r.message : String(r), 'error');
});

connect({ onNav: onServerNav, onConnection });
if (location.hash !== '#/' + keyFromHash()) history.replaceState(null, '', '#/' + keyFromHash());
showPage(keyFromHash());
