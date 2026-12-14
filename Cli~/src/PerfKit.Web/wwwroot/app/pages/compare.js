// Compare page: pick Trước / Sau sessions, compare them, show the metric sections, memory totals and memory diff,
// generate / open the compare report and ask Claude. Mirrors PerfKit.Desktop/Views/ComparePage.axaml.
// Delta colouring follows Desktop Converters.CompareBrush: Better → --ok, Worse → --danger, None → normal text.
// Entering the page (or the server's `nav` after Sessions "So sánh") runs the server hooks that load the pair.
import { h, button, card, setText, show, keyedList, gatedButtons } from '../ui.js';
import { pickPath } from '../folderPicker.js';

const DELTA_CLASS = { Better: 'delta-better', Worse: 'delta-worse' };

/**
 * A plain (unsorted) table. `columns`: [{ label, cls?, value(row) → string, cellClass?(row) → string|null }].
 * Rows are keyed by index and updated in place; `update(rows)` skips the work when the rows did not change.
 */
function staticTable(columns, { className = '' } = {}) {
    const tbody = h('tbody');
    const el = h('div', { class: ['dt', 'cmp-table', className] },
        h('div', { class: 'dt-scroll' },
            h('table', null,
                h('thead', null, h('tr', null, columns.map(c => h('th', { class: c.cls, style: c.width ? { width: c.width } : null }, c.label)))),
                tbody)));
    let sig = null;
    function create() {
        const tr = h('tr');
        tr.__cells = columns.map(c => { const td = h('td', { class: c.cls }); tr.appendChild(td); return td; });
        return tr;
    }
    function update(tr, row) {
        columns.forEach((c, i) => {
            const td = tr.__cells[i];
            setText(td, c.value(row));
            const extra = c.cellClass ? c.cellClass(row) : null;
            if (td.__extra !== extra) {
                if (td.__extra) td.classList.remove(td.__extra);
                if (extra) td.classList.add(extra);
                td.__extra = extra;
            }
        });
    }
    return {
        el,
        update(rows) {
            const list = Array.isArray(rows) ? rows : [];
            const s = JSON.stringify(list);
            if (s === sig) return;
            sig = s;
            keyedList(tbody, list.map((r, i) => ({ r, i })), x => x.i, create, (tr, x) => update(tr, x.r));
        },
    };
}

const deltaColumns = first => [
    { label: first, value: r => r.name || '' },
    { label: 'Trước', cls: 'align-right', width: '130px', value: r => r.before || '' },
    { label: 'Sau', cls: 'align-right', width: '130px', value: r => r.after || '' },
    { label: 'Chênh lệch', cls: 'align-right', width: '190px', value: r => r.delta || '', cellClass: r => DELTA_CLASS[r.colour] || null },
];

export function mount(el, ctx) {
    const cleanups = [];
    const run = action => () => ctx.cmd('compare', action);
    const gates = gatedButtons();

    // ---------- Pair ----------
    async function pick(baseline) {
        const path = await pickPath({ title: baseline ? 'Chọn session Trước' : 'Chọn session Sau' });
        if (path != null) await ctx.cmd('compare', baseline ? 'pickBaseline' : 'pickCurrent', { path });
    }
    const baselineText = h('div', { class: 'pair-path' });
    const currentText = h('div', { class: 'pair-path' });
    const pairCard = card(null,
        h('div', { class: 'pair-grid' },
            h('span', { class: 'pair-label' }, 'Trước (baseline):'), baselineText,
            gates.add('Chọn…', () => pick(true), s => s.canAct),
            h('span', { class: 'pair-label' }, 'Sau (current):'), currentText,
            gates.add('Chọn…', () => pick(false), s => s.canAct)));

    // ---------- Actions ----------
    const openReportBtn = button('Mở report', run('openReport'));
    const toolbar = h('div', { class: 'row toolbar' },
        gates.add('Đổi chiều', run('swap'), s => s.canAct),
        gates.add('So sánh', run('compare'), s => s.canCompare, { kind: 'primary' }),
        gates.add('Phân tích bằng Claude', run('askClaude'), s => s.canCompare),
        gates.add('Tạo report so sánh', run('generate'), s => s.canReport),
        openReportBtn);

    // ---------- Progress / status ----------
    const progressText = h('span');
    const cancelBtn = gates.add('Huỷ', run('cancel'), s => s.canCancel, { small: true });
    const busyRow = h('div', { class: 'row busy-row', hidden: true },
        h('span', { class: 'spinner', 'aria-hidden': 'true' }), progressText, cancelBtn);
    const statusText = h('div', { class: 'status-line' });
    const errorText = h('div', { class: 'text-danger status-line', role: 'alert', hidden: true });
    const emptyHint = h('div', { class: 'muted status-line' },
        'Chọn hai session (Trước / Sau), hoặc chọn 2 session ở trang Sessions rồi bấm So sánh.');
    const statusBox = h('div', { class: 'stack status-box' }, busyRow, statusText, errorText, emptyHint);

    // ---------- Banner ----------
    const bannerTitle = h('div', { class: 'banner-title' });
    const bannerList = h('ul', { class: 'banner-list' });
    const banner = h('div', { class: 'banner', role: 'alert', hidden: true }, bannerTitle, bannerList);
    const comparable = h('div', { class: 'text-ok comparable', hidden: true }, 'So sánh được');

    // ---------- Sections ----------
    const sectionsHost = h('div', { class: 'cmp-sections' });
    function createSection() {
        const title = h('span');
        const table = staticTable(deltaColumns('Chỉ số'));
        const node = card(title, table.el);
        Object.assign(node, { __title: title, __table: table });
        return node;
    }
    function updateSection(node, s) {
        setText(node.__title, s.title || '');
        node.__table.update(s.rows);
    }

    // ---------- Memory ----------
    const memMessage = h('p', { class: 'muted mem-message', hidden: true });
    const totalsTable = staticTable(deltaColumns('Tổng'));
    const allocatedNote = h('p', { class: 'muted small-note' });
    const totalsBox = h('div', { class: 'stack', hidden: true }, totalsTable.el, allocatedNote);
    const diffTable = staticTable([
        { label: '', width: '60px', value: r => r.kind || '' },
        { label: 'Loại', width: '170px', value: r => r.type || '' },
        { label: 'Tên', value: r => r.displayName || r.name || '', cellClass: r => (r.isPerfKit ? 'perfkit-own' : null) },
        { label: 'Chênh lệch', cls: 'align-right', width: '110px', value: r => r.delta || '' },
        { label: 'Kích thước', cls: 'align-right muted', width: '170px', value: r => r.sizes || '' },
        { label: 'Số lượng', cls: 'align-right muted', width: '90px', value: r => r.counts || '' },
    ]);
    const diffBox = h('div', { hidden: true }, diffTable.el);
    const memoryCard = card('Memory (snapshot cuối mỗi bên)', memMessage, totalsBox, diffBox);

    el.append(
        h('div', { class: 'page-head' }, h('h1', { class: 'page-title' }, 'So sánh')),
        pairCard,
        toolbar,
        statusBox,
        banner,
        comparable,
        sectionsHost,
        memoryCard);

    const off = ctx.subscribe('compare', c => {
        if (!c) return;
        gates.sync(c);
        show(openReportBtn, !!c.canOpenReport);

        setText(baselineText, c.baselineText || '');
        setText(currentText, c.currentText || '');

        show(busyRow, !!c.busy);
        setText(progressText, c.progress || '');
        setText(statusText, c.status || '');
        show(statusText, !!c.status);
        setText(errorText, c.error || '');
        show(errorText, !!c.hasError);
        show(emptyHint, !c.hasResult);

        const blocked = !!c.isBlocked, caution = !!c.isCaution;
        banner.classList.toggle('danger', blocked);
        banner.classList.toggle('warn', !blocked && caution);
        show(banner, blocked || caution);
        setText(bannerTitle, c.bannerText || '');
        const msgs = Array.isArray(c.bannerMessages) ? c.bannerMessages : [];
        keyedList(bannerList, msgs.map((text, i) => ({ text, i })), m => m.i, () => h('li'), (li, m) => setText(li, m.text));
        show(comparable, !!c.isComparable);

        const sections = Array.isArray(c.sections) ? c.sections : [];
        keyedList(sectionsHost, sections.map((s, i) => ({ ...s, i })), s => s.i, createSection, updateSection);

        show(memoryCard, !!c.hasResult);
        setText(memMessage, c.memoryMessage || '');
        show(memMessage, !!c.hasMemoryMessage);
        totalsTable.update(c.memoryTotals);
        setText(allocatedNote, c.allocatedNote || '');
        show(allocatedNote, !!c.allocatedNote);
        show(totalsBox, !!c.hasMemoryTotals);
        diffTable.update(c.memoryRows);
        show(diffBox, !!c.hasMemoryRows);
    });
    cleanups.push(off);

    return () => { for (const fn of cleanups.splice(0)) { try { fn(); } catch (e) { console.error(e); } } };
}
