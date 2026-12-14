// Sortable, filterable data table with optional row selection.
import { h, setText, keyedList } from './ui.js';

/**
 * dataTable({ columns, rows, rowKey, selectable, selectedKeys, onSelect, filter, empty, onRowClick })
 *  - columns: [{ key, label, align?: 'left'|'right'|'center', sortable?: true, format?(value, row) → string|Node,
 *               sortValue?(row) → any, width? }]
 *  - rowKey: property name or function(row) → unique key
 *  - selectable: 'multi' (checkboxes) | 'single' (radios) | false
 *  - selectedKeys: initial selection (array); onSelect(keys[]) fires on every user change
 *  - filter: true → a text box above the table that keeps rows where any visible cell contains the text
 *  - onRowClick(row): optional; clicks on buttons/links/inputs inside a row are ignored
 * Returns { el, update(rows, selectedKeys?), selected() → keys[] }. update() reuses row nodes by key, so focus
 * and hover survive the frequent state pushes. Omit selectedKeys in update() to keep the current selection.
 */
export function dataTable({
    columns, rows = [], rowKey, selectable = false, selectedKeys = [], onSelect = null,
    filter = false, empty = 'Không có dữ liệu.', onRowClick = null,
}) {
    const keyOf = typeof rowKey === 'function' ? rowKey : r => r[rowKey];
    let data = rows || [];
    let selected = new Set((selectedKeys || []).map(String));
    let sortKey = null, sortDir = 1, query = '';

    const name = 'dt-' + Math.random().toString(36).slice(2);
    const headCheck = selectable === 'multi'
        ? h('input', { type: 'checkbox', 'aria-label': 'Chọn tất cả', onChange: () => toggleAll(headCheck.checked) })
        : null;
    const headRow = h('tr', null,
        selectable ? h('th', { class: 'sel' }, headCheck) : null,
        columns.map(c => {
            const th = h('th', {
                class: [c.align && 'align-' + c.align, c.sortable !== false && 'sortable'],
                style: c.width ? { width: c.width } : null,
            }, c.label, h('span', { class: 'sort' }));
            if (c.sortable !== false) th.addEventListener('click', () => {
                if (sortKey === c.key) sortDir = -sortDir; else { sortKey = c.key; sortDir = 1; }
                render();
            });
            th.__col = c;
            return th;
        }));
    const tbody = h('tbody');
    const filterInput = filter
        ? h('input', {
            class: 'input dt-filter', type: 'search', placeholder: 'Lọc…',
            onInput: () => { query = filterInput.value.trim().toLowerCase(); render(); },
        })
        : null;
    const el = h('div', { class: 'dt' },
        filterInput,
        h('div', { class: 'dt-scroll' }, h('table', null, h('thead', null, headRow), tbody)));

    function cellText(c, row) {
        const v = c.format ? c.format(row[c.key], row) : row[c.key];
        if (v instanceof Node) return v.textContent || '';
        return v == null ? '' : String(v);
    }

    function compare(a, b, c) {
        const va = c.sortValue ? c.sortValue(a) : a[c.key];
        const vb = c.sortValue ? c.sortValue(b) : b[c.key];
        if (va == null && vb == null) return 0;
        if (va == null) return 1;   // nulls last whatever the direction
        if (vb == null) return -1;
        if (typeof va === 'number' && typeof vb === 'number') return (va - vb) * sortDir;
        if (typeof va === 'boolean' && typeof vb === 'boolean') return ((va ? 1 : 0) - (vb ? 1 : 0)) * sortDir;
        return String(va).localeCompare(String(vb), 'vi', { numeric: true, sensitivity: 'base' }) * sortDir;
    }

    function visibleRows() {
        let list = data;
        if (query) list = list.filter(r => columns.some(c => cellText(c, r).toLowerCase().includes(query)));
        if (sortKey != null) {
            const c = columns.find(x => x.key === sortKey);
            if (c) list = list.map((r, i) => [r, i]).sort((x, y) => compare(x[0], y[0], c) || x[1] - y[1]).map(x => x[0]);
        }
        return list;
    }

    function emit() { if (onSelect) onSelect([...selected]); }

    function setSelected(key, on) {
        if (selectable === 'single') selected = on ? new Set([key]) : new Set();
        else if (on) selected.add(key); else selected.delete(key);
        render();
        emit();
    }

    function toggleAll(on) {
        for (const r of visibleRows()) { const k = String(keyOf(r)); if (on) selected.add(k); else selected.delete(k); }
        render();
        emit();
    }

    function createRow(row) {
        const tr = h('tr');
        const key = String(keyOf(row));
        tr.__key = key;
        if (selectable) {
            const box = h('input', {
                type: selectable === 'multi' ? 'checkbox' : 'radio', name, 'aria-label': 'Chọn dòng',
                onChange: () => setSelected(key, box.checked),
            });
            tr.__box = box;
            tr.appendChild(h('td', { class: 'sel' }, box));
        }
        tr.__cells = columns.map(c => {
            const td = h('td', { class: c.align && 'align-' + c.align });
            tr.appendChild(td);
            return td;
        });
        if (selectable || onRowClick) {
            tr.classList.add('clickable');
            tr.addEventListener('click', e => {
                if (e.target.closest('button, a, input, select, textarea, label')) return;
                if (onRowClick) onRowClick(tr.__row);
                else if (selectable === 'single') setSelected(key, true);
                else if (selectable === 'multi') setSelected(key, !selected.has(key));
            });
        }
        return tr;
    }

    function updateRow(tr, row) {
        tr.__row = row;
        const on = selected.has(tr.__key);
        tr.classList.toggle('selected', on);
        if (tr.__box && tr.__box.checked !== on) tr.__box.checked = on;
        columns.forEach((c, i) => {
            const td = tr.__cells[i];
            const v = c.format ? c.format(row[c.key], row) : row[c.key];
            if (v instanceof Node) td.replaceChildren(v);
            else if (td.firstChild && td.firstChild.nodeType !== Node.TEXT_NODE) td.textContent = v == null ? '' : String(v);
            else setText(td, v);
        });
    }

    function render() {
        for (const th of headRow.children) {
            if (!th.__col) continue;
            const mark = th.querySelector('.sort');
            setText(mark, th.__col.key === sortKey ? (sortDir > 0 ? '▲' : '▼') : '');
            th.setAttribute('aria-sort', th.__col.key === sortKey ? (sortDir > 0 ? 'ascending' : 'descending') : 'none');
        }
        const list = visibleRows();
        if (!list.length) {
            tbody.__keyed = null;
            const msg = data.length ? 'Không có dòng nào khớp bộ lọc.' : empty;
            tbody.replaceChildren(h('tr', { class: 'dt-empty' }, h('td', { colspan: columns.length + (selectable ? 1 : 0) }, msg)));
        } else {
            if (tbody.firstChild && tbody.firstChild.classList.contains('dt-empty')) tbody.replaceChildren();
            keyedList(tbody, list, keyOf, createRow, updateRow);
        }
        if (headCheck) {
            const keys = list.map(r => String(keyOf(r)));
            const n = keys.filter(k => selected.has(k)).length;
            headCheck.checked = n > 0 && n === keys.length;
            headCheck.indeterminate = n > 0 && n < keys.length;
            headCheck.disabled = keys.length === 0;
        }
    }

    render();
    return {
        el,
        update(newRows, newSelected) {
            data = newRows || [];
            if (newSelected !== undefined) selected = new Set((newSelected || []).map(String));
            render();
        },
        selected: () => [...selected],
    };
}
