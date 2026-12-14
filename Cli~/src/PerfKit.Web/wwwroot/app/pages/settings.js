// Settings page: tool paths, perf-data folder, defaults and the game repo list. Mirrors
// PerfKit.Desktop/Views/SettingsPage.axaml. Text fields send `set` when they lose focus (the `change` event), checkboxes
// on change; nothing is written to disk until "Lưu".
import { h, button, card, input, setText, show, keyedList, attempt } from '../ui.js';
import { pickPath } from '../folderPicker.js';

export function mount(el, ctx) {
    const cleanups = [];

    // Every set/setRepo is remembered so check/save buttons run after the edit that the blur just sent.
    let lastSet = Promise.resolve();
    function send(action, args) {
        lastSet = attempt(() => ctx.cmd('settings', action, args));
        return lastSet;
    }
    const afterEdits = (action) => async () => { await lastSet; await ctx.cmd('settings', action); };

    function syncInput(el, value) {
        if (document.activeElement === el) return;
        const v = value == null ? '' : String(value);
        if (el.value !== v) el.value = v;
    }

    const bound = []; // { el, key, kind }

    /** Text input for one `set` argument. */
    function textField(key, placeholder = '') {
        const el = input({ placeholder, attrs: { spellcheck: 'false' } });
        el.addEventListener('change', () => send('set', { [key]: el.value }));
        bound.push({ el, key, kind: 'text' });
        return el;
    }

    /** "Duyệt…" for a path field: opens the OS folder (or, with files = 'exe', file) dialog, then sends the chosen path. */
    function browse(el, onPick, title, files = false) {
        return button('Duyệt…', async () => {
            const path = await pickPath({ title, files, start: el.value.trim() });
            if (path == null) return;
            el.value = path;
            await onPick(path);
        });
    }

    function checkField(key, label) {
        const el = h('input', { type: 'checkbox', onChange: () => send('set', { [key]: el.checked }) });
        bound.push({ el, key, kind: 'check' });
        return h('label', { class: 'check' }, el, label);
    }

    const resultLine = () => h('div', { class: 'muted result-line' });

    function block(label, ...controls) {
        return h('div', { class: 'setting' }, h('div', { class: 'label' }, label), ...controls);
    }

    // ---------- Fields ----------
    const perfDataDir = textField('perfDataDir');
    const adbPath = textField('adbPath');
    const unityPath = textField('unityPath');
    const claudePath = textField('claudePath');
    const readerProjectPath = textField('readerProjectPath');
    const lastPackageId = textField('lastPackageId', 'com.company.game');
    const adbResult = resultLine();
    const unityResult = resultLine();
    const claudeResult = resultLine();

    const pathsCard = card('Đường dẫn',
        block('Thư mục perf-data',
            h('div', { class: 'path-row' }, perfDataDir,
                browse(perfDataDir, p => send('set', { perfDataDir: p }), 'Chọn thư mục perf-data'))),
        block('Đường dẫn adb (để trống = tự dò)',
            h('div', { class: 'path-row' }, adbPath,
                browse(adbPath, p => send('set', { adbPath: p }), 'Chọn adb', 'exe'),
                button('Kiểm tra', afterEdits('checkAdb'))),
            adbResult),
        block('Đường dẫn Unity (để trống = tự dò 6000.0.66f2)',
            h('div', { class: 'path-row' }, unityPath,
                browse(unityPath, p => send('set', { unityPath: p }), 'Chọn Unity', 'exe'),
                button('Kiểm tra', afterEdits('checkUnity'))),
            unityResult),
        block('Đường dẫn claude (để trống = tìm trong PATH)',
            h('div', { class: 'path-row' }, claudePath,
                browse(claudePath, p => send('set', { claudePath: p }), 'Chọn claude', 'exe'),
                button('Kiểm tra', afterEdits('checkClaude'))),
            claudeResult),
        block('Dự án SnapshotReader (để trống = dùng bản trong repo)',
            h('div', { class: 'path-row' }, readerProjectPath,
                browse(readerProjectPath, p => send('set', { readerProjectPath: p }), 'Chọn dự án SnapshotReader'))));

    const defaultsCard = card('Mặc định',
        block('Package ID gần nhất', h('div', { class: 'path-row' }, lastPackageId)),
        h('div', { class: 'stack checks-col' },
            checkField('autoExportSnapshots', 'Tự động xuất snapshot memory'),
            checkField('claudeInTerminal', 'Phân tích Claude: mở trong Terminal thay vì trong app'),
            checkField('claudeInDesktop', 'Phân tích Claude: mở trong Claude desktop (tab Code), ưu tiên hơn Terminal')));

    // ---------- Repos ----------
    const repoBody = h('tbody');
    const repoEmpty = h('p', { class: 'muted', hidden: true }, 'Chưa có repo nào. Bấm "Thêm" để khai báo.');
    const repoTable = h('div', { class: 'dt repo-table' },
        h('div', { class: 'dt-scroll' },
            h('table', null,
                h('thead', null, h('tr', null,
                    h('th', { style: { width: '200px' } }, 'gameId'),
                    h('th', null, 'Đường dẫn repo'),
                    h('th', { style: { width: '1%' } }))),
                repoBody)));

    function createRepo(r) {
        const tr = h('tr');
        const gameId = input({ placeholder: 'gameId', attrs: { spellcheck: 'false' } });
        const path = input({ placeholder: 'Đường dẫn repo', attrs: { spellcheck: 'false' } });
        gameId.addEventListener('change', () => send('setRepo', { index: tr.__index, gameId: gameId.value }));
        path.addEventListener('change', () => send('setRepo', { index: tr.__index, path: path.value }));
        const pick = browse(path, p => send('setRepo', { index: tr.__index, path: p }), 'Chọn thư mục repo');
        const remove = button('Xóa', async () => { await lastSet; await ctx.cmd('settings', 'removeRepo', { index: tr.__index }); },
            { kind: 'danger', small: true });
        tr.append(
            h('td', null, gameId),
            h('td', null, h('div', { class: 'path-row' }, path, pick)),
            h('td', null, remove));
        Object.assign(tr, { __gameId: gameId, __path: path });
        return tr;
    }
    function updateRepo(tr, r) {
        tr.__index = r.index;
        syncInput(tr.__gameId, r.gameId);
        syncInput(tr.__path, r.path);
    }

    const reposCard = card('Repo của game (gameId / đường dẫn)',
        { actions: [button('Thêm', afterEdits('addRepo'), { small: true })] },
        repoTable, repoEmpty);

    // ---------- Save ----------
    const saveResult = h('div', { class: 'result-line', role: 'status' });
    const saveRow = h('div', { class: 'row save-row' }, button('Lưu', afterEdits('save'), { kind: 'primary' }), saveResult);

    el.append(
        h('div', { class: 'page-head' }, h('h1', { class: 'page-title' }, 'Cài đặt')),
        h('div', { class: 'settings-form' }, pathsCard, defaultsCard, reposCard, saveRow));

    const off = ctx.subscribe('settings', s => {
        if (!s) return;
        for (const b of bound) {
            if (b.kind === 'check') b.el.checked = !!s[b.key];
            else syncInput(b.el, s[b.key]);
        }
        setText(adbResult, s.adbResult || '');
        setText(unityResult, s.unityResult || '');
        setText(claudeResult, s.claudeResult || '');
        for (const r of [adbResult, unityResult, claudeResult]) show(r, !!r.textContent);
        setText(saveResult, s.saveResult || '');

        const repos = Array.isArray(s.repos) ? s.repos : [];
        keyedList(repoBody, repos, r => r.index, createRepo, updateRepo);
        show(repoTable, repos.length > 0);
        show(repoEmpty, repos.length === 0);
    });
    cleanups.push(off);

    return () => { for (const fn of cleanups.splice(0)) { try { fn(); } catch (e) { console.error(e); } } };
}
