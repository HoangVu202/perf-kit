// Memory page: pick a session and snapshot, see the memory totals, browse native objects (type / name filter),
// duplicates, configuration findings and leak suspects; export snapshots; ask Claude.
// Mirrors PerfKit.Desktop/Views/MemoryPage.axaml (its four tabs become the tab bar above the tables).
// The server caps `rows` at 1000 (`rowsTotal` is the real count). Tables are only re-rendered when their data changed,
// so the frequent pushes while exporting do not rebuild 1000 rows each time.
import { h, button, card, setText, show, gatedButtons, attempt } from '../ui.js';
import { dataTable } from '../table.js';
import { pickPath } from '../folderPicker.js';

const DEBOUNCE_MS = 300;
const MAX_ROWS = 1000;

const own = (v, r) => (r.isPerfKit ? h('span', { class: 'perfkit-own' }, v || '') : (v || ''));
/** Raw number to sort a text cell by: the last signed number in it ("1.0 MB → 2.5 MB" → 2.5, "-1.2 MB" → -1.2). */
const lastNum = t => { const m = String(t ?? '').match(/[-+]?\d+(?:\.\d+)?/g); return m ? Number(m[m.length - 1]) : 0; };

/** Cheap 32-bit FNV-1a over the fields shown in the object table (1000 rows hash in well under a millisecond). */
function rowsHash(rows) {
    let x = 0x811c9dc5;
    const mix = str => {
        for (let i = 0; i < str.length; i++) { x ^= str.charCodeAt(i); x = Math.imul(x, 0x01000193); }
        x ^= 0x1f; x = Math.imul(x, 0x01000193);
    };
    for (const r of rows) { mix(String(r.type)); mix(String(r.displayName)); mix(String(r.size)); mix(String(r.flags)); mix(r.isPerfKit ? '1' : '0'); }
    return (x >>> 0).toString(16);
}

export function mount(el, ctx) {
    const cleanups = [];
    const run = action => () => ctx.cmd('memory', action);
    const gates = gatedButtons();

    // ---------- Debounced `set` (type, name filter) ----------
    const pending = new Map(); // arg → { timer, value }
    let inflight = 0;
    let lastSet = Promise.resolve();
    function sendSet(args) {
        inflight++;
        lastSet = attempt(() => ctx.cmd('memory', 'set', args)).finally(() => { inflight--; });
        return lastSet;
    }
    function queueSet(name, value) {
        const p = pending.get(name);
        if (p) clearTimeout(p.timer);
        pending.set(name, { value, timer: setTimeout(() => { pending.delete(name); sendSet({ [name]: value }); }, DEBOUNCE_MS) });
    }
    async function flush() {
        for (const [name, p] of [...pending]) { clearTimeout(p.timer); pending.delete(name); sendSet({ [name]: p.value }); }
        await lastSet;
    }
    // On unmount, send any queued value now instead of dropping the user's last edit.
    cleanups.push(() => {
        for (const [name, p] of [...pending]) { clearTimeout(p.timer); pending.delete(name); sendSet({ [name]: p.value }); }
    });
    const quiet = name => !pending.has(name) && inflight === 0;

    // ---------- Toolbar ----------
    const snapSelect = h('select', { class: 'input snap-select', 'aria-label': 'Snapshot' });
    snapSelect.addEventListener('change', async () => {
        await flush();
        attempt(() => ctx.cmd('memory', 'set', { snapshotId: snapSelect.value }));
    });
    const toolbar = h('div', { class: 'row toolbar' },
        gates.add('Chọn session…', async () => {
            const path = await pickPath({ title: 'Chọn thư mục session' });
            if (path != null) await ctx.cmd('memory', 'pickSession', { path });
        }, s => s.canAct),
        gates.add('Phân tích bằng Claude', async () => { await flush(); await ctx.cmd('memory', 'askClaude'); }, s => s.canAct),
        h('span', { class: 'muted' }, 'Snapshot:'),
        snapSelect);
    const sessionText = h('div', { class: 'muted status-line' });

    // ---------- Progress / export / status ----------
    const progressText = h('span');
    const busyRow = h('div', { class: 'row busy-row', hidden: true },
        h('span', { class: 'spinner', 'aria-hidden': 'true' }), progressText,
        button('Huỷ', run('cancel'), { small: true }));
    const exportText = h('div', { class: 'banner-text' });
    const exportPanel = h('div', { class: 'banner warn', hidden: true },
        exportText,
        h('div', { class: 'row' }, gates.add('Xuất snapshot', run('export'), s => s.canAct, { kind: 'primary' })));
    const statusText = h('div', { class: 'status-line' });
    const errorText = h('div', { class: 'text-danger status-line', role: 'alert', hidden: true });
    const statusBox = h('div', { class: 'stack status-box' }, busyRow, exportPanel, statusText, errorText);

    // ---------- Totals ----------
    // Memory values are texts like "561.1 MB (trên máy 470.2 MB)": the part before the first " (" is shown big and
    // the parenthesised rest verbatim on a smaller muted line, so nothing is ever cut off.
    function memTile(label, accent) {
        const labelEl = h('div', { class: 'label' }, label);
        const num = h('div', { class: ['big-num', 'mem-num', 'accent-' + accent] }, '—');
        const sub = h('div', { class: 'muted mem-sub', hidden: true });
        const el = h('div', { class: 'metric mem-tile' }, labelEl, num, sub);
        el.label = labelEl;
        el.set = text => {
            const s = text == null || text === '' ? '—' : String(text);
            const i = s.indexOf(' (');
            setText(num, i > 0 ? s.slice(0, i) : s);
            setText(sub, i > 0 ? s.slice(i + 1) : '');
            show(sub, i > 0);
            el.setAttribute('aria-label', labelEl.textContent + ': ' + s);
        };
        return el;
    }
    const tiles = {
        resident: memTile('Resident', 'teal'),
        allocated: memTile('Allocated', 'blue'),
        native: memTile('Native', 'violet'),
        managed: memTile('Managed', 'amber'),
        graphics: memTile('Graphics', 'teal'),
        untracked: memTile('Untracked', 'blue'),
    };
    const tileLabel = t => t.label;
    const allocatedNote = h('p', { class: 'muted small-note' });
    const totalsCard = card('Tổng memory',
        h('div', { class: 'mem-tiles' }, Object.values(tiles)),
        allocatedNote);

    const warnings = h('div', { class: 'banner info', hidden: true }, h('div', { class: 'banner-text' }));
    const perfkitNote = h('p', { class: 'muted small-note' },
        'Object đánh dấu (PerfKit) do chính PerfKit tạo ra (ví dụ buffer chụp màn hình), không phải của game.');

    // ---------- Tab: Object native ----------
    const typeSelect = h('select', { class: 'input type-select', 'aria-label': 'Loại' });
    typeSelect.addEventListener('change', () => queueSet('selectedType', typeSelect.value));
    const nameInput = h('input', { class: 'input name-filter', type: 'search', placeholder: 'Lọc theo tên…', 'aria-label': 'Tên' });
    nameInput.addEventListener('input', () => queueSet('nameFilter', nameInput.value));
    const rowsSummary = h('span', { class: 'muted' });
    const capNote = h('div', { class: 'muted small-note', hidden: true });
    const objectsTable = dataTable({
        columns: [
            { key: 'type', label: 'Loại', width: '190px' },
            { key: 'displayName', label: 'Tên', format: own },
            { key: 'size', label: 'Kích thước', align: 'right', width: '120px', sortValue: r => r.bytes },
            { key: 'flags', label: 'Persistent / DDOL', width: '170px', format: v => h('span', { class: 'muted' }, v || '') },
        ],
        rowKey: '_k',
        empty: 'Chưa có object. Chọn session có snapshot đã xuất.',
    });
    const objectsPane = h('div', { class: 'stack' },
        h('div', { class: 'row' },
            h('span', { class: 'muted' }, 'Loại:'), typeSelect,
            h('span', { class: 'muted' }, 'Tên:'), nameInput,
            rowsSummary),
        capNote,
        objectsTable.el);

    // ---------- Tab: Trùng ----------
    const dupTable = dataTable({
        columns: [
            { key: 'type', label: 'Loại', width: '190px' },
            { key: 'displayName', label: 'Tên' },
            { key: 'count', label: 'SL', align: 'right', width: '70px' },
            { key: 'each', label: 'Mỗi cái', align: 'right', width: '110px', sortValue: r => (parseFloat(r.each) || 0) },
            { key: 'wasted', label: 'Lãng phí', align: 'right', width: '120px', sortValue: r => (parseFloat(r.wasted) || 0) },
        ],
        rowKey: '_k',
        empty: 'Không có object trùng.',
    });
    const dupPane = h('div', { class: 'stack' }, dupTable.el);

    // ---------- Tab: Lỗi cấu hình ----------
    const findingsMessage = h('p', { class: 'status-line', hidden: true });
    const findingDetail = (v, r) => h('div', { class: 'finding-detail' },
        h('div', null, r.paths || ''),
        r.detail ? h('div', { class: 'muted' }, r.detail) : null,
        r.flags ? h('div', { class: 'accent-amber' }, r.flags) : null);
    const findingsTable = dataTable({
        columns: [
            { key: 'kind', label: 'Lỗi', width: '160px' },
            { key: 'type', label: 'Loại', width: '130px' },
            { key: 'displayName', label: 'Tên', width: '220px' },
            { key: 'size', label: 'Kích thước', align: 'right', width: '100px', sortValue: r => (parseFloat(r.size) || 0) },
            { key: 'paths', label: 'Đường dẫn / chi tiết', format: findingDetail },
        ],
        rowKey: '_k',
        empty: 'Không có lỗi cấu hình.',
    });
    const findingsPane = h('div', { class: 'stack' }, findingsMessage, findingsTable.el);

    // ---------- Tab: Leak ----------
    const leakMessage = h('p', { class: 'status-line', hidden: true });
    const leakSummary = h('p', { class: 'status-line leak-summary', hidden: true });
    const changesTable = dataTable({
        columns: [
            { key: 'kind', label: '', width: '60px' },
            { key: 'type', label: 'Loại', width: '170px' },
            { key: 'displayName', label: 'Tên', format: own },
            { key: 'deltaText', label: 'Chênh lệch', align: 'right', width: '110px', sortValue: r => lastNum(r.deltaText) },
            { key: 'sizes', label: 'Kích thước', width: '170px', sortValue: r => lastNum(r.sizes), format: v => h('span', { class: 'muted' }, v || '') },
            { key: 'counts', label: 'Số lượng', width: '90px', sortValue: r => lastNum(r.counts), format: v => h('span', { class: 'muted' }, v || '') },
        ],
        rowKey: '_k',
        empty: 'Không có thay đổi.',
    });
    const suspectsTitle = h('div', { class: 'sub-title' }, 'Nghi leak (tăng qua các snapshot)');
    const suspectsTable = dataTable({
        columns: [
            { key: 'type', label: 'Loại', width: '170px' },
            { key: 'displayName', label: 'Tên' },
            { key: 'kind', label: 'Kiểu', width: '150px' },
            { key: 'counts', label: 'Số lượng', width: '150px', sortValue: r => lastNum(r.counts) },
            { key: 'sizes', label: 'Kích thước', sortValue: r => lastNum(r.sizes) },
        ],
        rowKey: '_k',
        empty: 'Không có object nghi leak.',
    });
    const leakData = h('div', { class: 'stack', hidden: true }, leakSummary, changesTable.el, suspectsTitle, suspectsTable.el);
    const leakPane = h('div', { class: 'stack' }, leakMessage, leakData);

    // ---------- Tabs ----------
    const TABS = [
        { key: 'objects', label: 'Object native', pane: objectsPane },
        { key: 'dups', label: 'Trùng', pane: dupPane },
        { key: 'findings', label: 'Lỗi cấu hình', pane: findingsPane },
        { key: 'leak', label: 'Leak', pane: leakPane },
    ];
    let activeTab = 'objects';
    const tabButtons = TABS.map(t => {
        const b = h('button', { type: 'button', class: 'tab', role: 'tab', onClick: () => selectTab(t.key) }, t.label);
        b.__key = t.key;
        return b;
    });
    function selectTab(key) {
        activeTab = key;
        tabButtons.forEach(b => {
            const on = b.__key === key;
            b.classList.toggle('active', on);
            b.setAttribute('aria-selected', on ? 'true' : 'false');
        });
        for (const t of TABS) show(t.pane, t.key === key);
    }
    const tabsCard = h('section', { class: 'card' },
        h('div', { class: 'tabs', role: 'tablist' }, tabButtons),
        TABS.map(t => t.pane));
    selectTab(activeTab);

    el.append(
        h('div', { class: 'page-head' }, h('h1', { class: 'page-title' }, 'Memory')),
        toolbar,
        sessionText,
        statusBox,
        totalsCard,
        warnings,
        perfkitNote,
        tabsCard);

    // ---------- Render ----------
    function syncOptions(select, items, valueOf, labelOf, selected) {
        const sig = JSON.stringify(items.map(i => [valueOf(i), labelOf(i)]));
        if (select.__sig !== sig) {
            select.__sig = sig;
            select.replaceChildren(...items.map(i => h('option', { value: valueOf(i) }, labelOf(i))));
        }
        const v = selected == null ? '' : String(selected);
        if (select.value !== v) select.value = v;
    }
    const sigs = {};
    function updateTable(name, table, items, sig) {
        if (sigs[name] === sig) return;
        sigs[name] = sig;
        table.update(items.map((r, i) => ({ ...r, _k: i })));
    }
    const arr = v => (Array.isArray(v) ? v : []);

    const off = ctx.subscribe('memory', m => {
        if (!m) return;
        gates.sync(m);

        const snaps = arr(m.snapshots);
        syncOptions(snapSelect, snaps, s => s.id, s => s.name || s.id, m.selectedSnapshotId);
        snapSelect.disabled = !m.canAct || snaps.length === 0;
        setText(sessionText, m.sessionText || '');
        show(sessionText, !!m.sessionText);

        show(busyRow, !!m.busy);
        setText(progressText, m.progress || '');
        setText(exportText, m.exportText || '');
        show(exportPanel, !!m.showExport);
        setText(statusText, m.status || '');
        show(statusText, !!m.status);
        setText(errorText, m.error || '');
        show(errorText, !!m.hasError);

        setText(tileLabel(tiles.resident), m.residentLabel || 'Resident');
        setText(tileLabel(tiles.allocated), m.allocatedLabel || 'Allocated');
        tiles.allocated.title = m.allocatedNote || '';
        tiles.resident.set(m.residentText || '—');
        tiles.allocated.set(m.allocatedText || '—');
        tiles.native.set(m.nativeText || '—');
        tiles.managed.set(m.managedText || '—');
        tiles.graphics.set(m.graphicsText || '—');
        tiles.untracked.set(m.untrackedText || '—');
        setText(allocatedNote, m.allocatedNote || '');
        show(allocatedNote, !!m.allocatedNote);

        setText(warnings.firstChild, m.warningsText || '');
        show(warnings, !!m.hasWarnings);

        // Object native
        syncOptions(typeSelect, arr(m.types), t => t, t => t, quiet('selectedType') ? m.selectedType : typeSelect.value);
        typeSelect.disabled = !m.canAct;
        if (document.activeElement !== nameInput && quiet('nameFilter')) {
            const v = m.nameFilter == null ? '' : String(m.nameFilter);
            if (nameInput.value !== v) nameInput.value = v;
        }
        nameInput.disabled = !m.canAct;
        setText(rowsSummary, m.rowsSummary || '');
        const rows = arr(m.rows);
        const total = Number(m.rowsTotal) || 0;
        setText(capNote, total > MAX_ROWS ? `Đang hiển thị ${rows.length} / ${total} object lớn nhất. Lọc theo loại hoặc tên để thu hẹp.` : '');
        show(capNote, total > MAX_ROWS);
        updateTable('rows', objectsTable, rows, [rows.length, total, rowsHash(rows)].join('|'));

        // Trùng / Lỗi cấu hình / Leak (small lists: a JSON signature is cheap)
        const dups = arr(m.duplicates), findings = arr(m.findings), changes = arr(m.changes), suspects = arr(m.suspects);
        updateTable('dups', dupTable, dups, JSON.stringify(dups));
        setText(findingsMessage, m.findingsMessage || '');
        show(findingsMessage, !!m.hasFindingsMessage);
        updateTable('findings', findingsTable, findings, JSON.stringify(findings));
        setText(leakMessage, m.leakMessage || '');
        show(leakMessage, !!m.hasLeakMessage);
        setText(leakSummary, m.leakSummary || '');
        show(leakSummary, !!m.leakSummary);
        show(leakData, !!m.hasLeakData);
        updateTable('changes', changesTable, changes, JSON.stringify(changes));
        updateTable('suspects', suspectsTable, suspects, JSON.stringify(suspects));
    });
    cleanups.push(off);

    return () => { for (const fn of cleanups.splice(0)) { try { fn(); } catch (e) { console.error(e); } } };
}
