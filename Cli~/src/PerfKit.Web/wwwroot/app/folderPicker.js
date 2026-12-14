// Folder / file picker. The browser never hands a page the full path of a local file, so the server (same machine)
// opens the operating system's own dialog via POST /api/pick. Where that is unavailable (501: not Windows/macOS, or
// the dialog failed) the page falls back to its own browser over GET /api/browse (names only, never file contents).
import { h, button, modal, setText, toast } from './ui.js';
import { get, qs } from './api.js';

const isSep = c => c === '\\' || c === '/';

/** Joins a listed folder and a child name using the folder's own separator style. */
function join(base, name) {
    if (!base) return name; // the roots listing returns full paths
    const sep = base.includes('\\') ? '\\' : '/';
    return isSep(base[base.length - 1]) ? base + name : base + sep + name;
}

/** Breadcrumbs for an absolute path: [{label, path}], root first ("C:\", "/"), then each folder. */
function crumbsOf(path) {
    if (!path) return [];
    const out = [];
    let i = 0;
    if (/^[A-Za-z]:[\\/]/.test(path)) { out.push({ label: path.slice(0, 2), path: path.slice(0, 3) }); i = 3; }
    else if (path[0] === '/') { out.push({ label: '/', path: '/' }); i = 1; }
    let start = i;
    for (; i <= path.length; i++) {
        if (i === path.length || isSep(path[i])) {
            if (i > start) out.push({ label: path.slice(start, i), path: path.slice(0, i) });
            start = i + 1;
        }
    }
    return out;
}

let nativeUnavailable = false; // set after the first 501, so later picks go straight to the in-page browser

/**
 * Asks the server to show the OS dialog. Resolves with the path, null (cancelled / a dialog is already open), or
 * undefined when the native dialog is unavailable and the caller should use the in-page picker.
 */
async function pickNative({ title, files, start }) {
    if (nativeUnavailable) return undefined;
    let r;
    try {
        r = await fetch('/api/pick', {
            method: 'POST', credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'X-PerfKit': '1' },
            body: JSON.stringify({ kind: files ? 'file' : 'folder', title, start, filter: files ? files : null }),
        });
    } catch {
        return undefined;
    }
    if (r.ok) {
        const j = await r.json().catch(() => null);
        return j && typeof j.path === 'string' && j.path ? j.path : null;
    }
    if (r.status === 409) {
        toast('Hộp chọn đang mở — chọn xong hoặc đóng nó trước.', 'error');
        return null;
    }
    if (r.status === 501) nativeUnavailable = true;
    return undefined;
}

/**
 * pickPath({ title, files: false | 'snap' | 'exe', start }) → Promise<string | null>
 * Opens the OS dialog when possible, otherwise the in-page browser.
 *  - files: false picks a folder; 'snap' picks a meta.json / *.snap file; 'exe' picks a program (any file in the
 *    in-page browser).
 *  - start: folder (or file) to open first.
 * Cancel / Escape → null.
 */
export async function pickPath(opts = {}) {
    const native = await pickNative(opts);
    return native !== undefined ? native : pickInPage(opts);
}

/**
 * In-page fallback over GET /api/browse.
 *  - files: 'snap' also lists *.snap and meta.json files, 'exe' lists every file; picking one returns its full path.
 *  - start: folder to open first; when it cannot be listed the picker falls back to the roots (home + drives).
 * "Chọn" returns the selected file, or the current folder when no file is selected. Cancel / Escape → null.
 */
function pickInPage({ title = 'Chọn thư mục', files = false, start = '' } = {}) {
    return new Promise(resolve => {
        let current = null;      // last successful listing
        let chosenFile = null;   // full path of the selected file (files mode)
        let settled = false;
        let seq = 0;

        const finish = value => {
            if (settled) return;
            settled = true;
            resolve(value);
            dlg.close();
        };

        const crumbs = h('div', { class: 'crumbs' });
        const list = h('div', { class: 'fp-list', role: 'listbox' });
        const error = h('div', { class: 'fp-error', role: 'alert' });
        const pathInput = h('input', {
            class: 'input', type: 'text', placeholder: 'Nhập đường dẫn rồi nhấn Enter', spellcheck: 'false',
            style: { flex: '1' },
        });
        pathInput.addEventListener('keydown', e => {
            if (e.key === 'Enter') { e.preventDefault(); const v = pathInput.value.trim(); load(v); }
        });
        const upBtn = button('↑ Lên', () => { if (current && current.parent != null) load(current.parent); }, { small: true, title: 'Thư mục cha' });
        const chooseBtn = button('Chọn', () => {
            if (chosenFile) finish(chosenFile);
            else if (current && current.path) finish(current.path);
        }, { kind: 'primary' });
        const cancelBtn = button('Huỷ', () => finish(null));

        const dlg = modal({
            title,
            body: [
                h('div', { class: 'row' }, upBtn, pathInput, button('Mở', () => load(pathInput.value.trim()), { small: true })),
                crumbs,
                list,
                error,
            ],
            footer: [cancelBtn, chooseBtn],
            onClose: () => { if (!settled) { settled = true; resolve(null); } },
        });

        function renderCrumbs(path) {
            const parts = [{ label: 'Máy tính', path: '' }, ...crumbsOf(path)];
            crumbs.replaceChildren();
            parts.forEach((p, i) => {
                if (i) crumbs.appendChild(h('span', { class: 'sep' }, '›'));
                const last = i === parts.length - 1;
                crumbs.appendChild(h('button', {
                    type: 'button', class: ['crumb', last && 'current'], disabled: last,
                    onClick: () => load(p.path),
                }, p.label));
            });
        }

        function updateChoose() {
            chooseBtn.disabled = !(chosenFile || (current && current.path));
        }

        function render(listing) {
            current = listing;
            chosenFile = null;
            pathInput.value = listing.path || '';
            renderCrumbs(listing.path);
            upBtn.disabled = listing.parent == null;
            list.replaceChildren();
            const items = [];
            for (const d of listing.dirs || []) {
                const full = join(listing.path, d);
                const b = h('button', { type: 'button', class: 'fp-item dir', role: 'option', title: full },
                    h('span', { class: 'fp-icon' }, '▸'), listing.path ? d : full);
                b.addEventListener('click', () => load(full));
                items.push(b);
            }
            for (const f of listing.files || []) {
                const full = join(listing.path, f);
                const b = h('button', { type: 'button', class: 'fp-item file', role: 'option', title: full },
                    h('span', { class: 'fp-icon' }, '◆'), f);
                b.addEventListener('click', () => {
                    chosenFile = full;
                    list.querySelectorAll('.fp-item.selected').forEach(x => x.classList.remove('selected'));
                    b.classList.add('selected');
                    updateChoose();
                });
                b.addEventListener('dblclick', () => finish(full));
                items.push(b);
            }
            if (!items.length) items.push(h('div', { class: 'fp-empty' }, files ? 'Không có thư mục con hay tệp phù hợp.' : 'Không có thư mục con.'));
            list.append(...items);
            list.scrollTop = 0;
            updateChoose();
        }

        async function load(path, { fallback = false } = {}) {
            const my = ++seq;
            setText(error, '');
            try {
                const listing = await get('/api/browse' + qs({ path, files: files === 'snap' ? 'snap' : files ? 'all' : null }));
                if (my !== seq || settled) return;
                render(listing);
            } catch (e) {
                if (my !== seq || settled) return;
                if (fallback) await load(''); // show the roots, keep the reason the start folder failed
                if (!settled) setText(error, e.message);
            }
        }

        updateChoose();
        load(start || '', { fallback: !!start });
        pathInput.focus();
    });
}
