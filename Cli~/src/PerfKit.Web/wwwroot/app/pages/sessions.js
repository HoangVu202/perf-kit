// Sessions page: local perf-data sessions, report generation, open report/folder, compare and Claude analysis.
// Mirrors PerfKit.Desktop/Views/SessionsPage.axaml. The server's `selectedDirs` drives the checkboxes, so a selection
// the server clears (e.g. after "So sánh") is cleared here too. Entering the page already runs the server's refresh.
import { h, button, card, setText, show, keyedList, gatedButtons, attempt } from '../ui.js';
import { dataTable } from '../table.js';
import { pickPath } from '../folderPicker.js';

// A "measured?" column: ✓ in green, – muted, ? (not analyzed yet) with a hint.
function cap(key, label, title) {
    return {
        key, label, width: '92px', align: 'center',
        format: v => h('span', {
            class: v === '✓' ? 'cap-yes' : v === '?' ? 'cap-unknown' : 'cap-no',
            title: v === '✓' ? title : v === '?' ? 'Chưa phân tích: bấm "Tạo report" để biết' : 'Không đo được trong phiên này',
        }, v || '–'),
    };
}

export function mount(el, ctx) {
    const cleanups = [];
    let last = null;
    const run = action => () => ctx.cmd('sessions', action);
    const gates = gatedButtons();

    // ---------- Toolbar ----------
    const toolbar = h('div', { class: 'row toolbar' },
        gates.add('Làm mới', run('refresh'), s => s.canAct),
        gates.add('Chọn thư mục…', async () => {
            const path = await pickPath({ title: 'Chọn thư mục session', start: (last && last.targetDir) || '' });
            if (path != null) await ctx.cmd('sessions', 'pickPath', { path });
        }, s => s.canAct),
        gates.add('Chọn file…', async () => {
            const path = await pickPath({
                title: 'Chọn meta.json hoặc file .snap trong session', files: 'snap',
                start: (last && last.targetDir) || '',
            });
            if (path != null) await ctx.cmd('sessions', 'pickPath', { path });
        }, s => s.canAct),
        gates.add('Tạo report', run('generate'), s => s.canAct, { kind: 'primary' }),
        gates.add('Mở report', run('openReport'), s => s.canOpenReport),
        gates.add('Mở thư mục', run('openFolder'), s => s.hasTarget),
        gates.add('So sánh', run('compare'), s => s.canCompare),
        gates.add('Phân tích bằng Claude', run('askClaude'), s => s.hasTarget),
        gates.add('Xoá session', async () => {
            const dirs = (last && Array.isArray(last.selectedDirs)) ? last.selectedDirs : [];
            if (!dirs.length) return;
            const names = dirs.map(d => d.split(/[\\/]/).filter(Boolean).slice(-2).join('/'));
            const msg = `Chuyển ${dirs.length} session vào Thùng rác?\n\n${names.join('\n')}\n\n` +
                'Cả thư mục session (dữ liệu đo, snapshot, report) sẽ bị chuyển vào Thùng rác; khôi phục được từ Thùng rác.';
            if (!confirm(msg)) return;
            await ctx.cmd('sessions', 'delete');
        }, s => s.canDelete, { kind: 'danger' }));

    // ---------- Progress / export prompt / status ----------
    const progressText = h('span');
    const busyRow = h('div', { class: 'row busy-row', hidden: true },
        h('span', { class: 'spinner', 'aria-hidden': 'true' }), progressText,
        button('Huỷ', run('cancel'), { small: true }));
    const exportText = h('div', { class: 'banner-text' });
    const exportPanel = h('div', { class: 'banner warn', role: 'alert', hidden: true },
        exportText,
        h('div', { class: 'row' },
            button('Export snapshot trước', run('exportFirst'), { kind: 'primary' }),
            button('Bỏ qua', run('skipExport'))));
    const statusText = h('div', { class: 'status-line' });
    const errorText = h('div', { class: 'text-danger status-line', role: 'alert', hidden: true });
    const pickedText = h('div', { class: 'status-line picked-line', hidden: true });
    const statusBox = h('div', { class: 'stack status-box' }, busyRow, exportPanel, statusText, errorText, pickedText);

    // ---------- Table ----------
    const table = dataTable({
        columns: [
            { key: 'game', label: 'Game' },
            { key: 'version', label: 'Version', width: '90px' },
            { key: 'date', label: 'Ngày', width: '140px', format: v => h('span', { class: 'mono' }, v || '') },
            { key: 'scenario', label: 'Kịch bản' },
            { key: 'device', label: 'Máy' },
            { key: 'validation', label: 'Kiểm tra', width: '90px' },
            // What the session measured: ✓ có, – không có, ? chưa phân tích (bấm "Tạo report")
            cap('devBuild', 'Dev build', 'Development build: có marker, GC, main / render thread, draw call'),
            cap('deviceStats', 'CPU/RAM máy', 'CPU %, PSS, RAM máy đọc qua adb hoặc trong game'),
            cap('gpuBusy', 'GPU bận', 'GPU bận % (Adreno, đọc qua adb lúc đo)'),
            cap('power', 'Công suất', 'Công suất / dòng điện, chỉ có khi chạy bằng pin (adb WiFi)'),
            cap('thermal', 'Nhiệt độ', 'Nhiệt độ pin, trạng thái nhiệt'),
            cap('snapshot', 'Snapshot', 'Có memory snapshot (.snap)'),
        ],
        rowKey: 'directory',
        selectable: 'multi',
        filter: true,
        empty: 'Chưa có session nào trong thư mục perf-data. Pull session ở trang Thiết bị, hoặc bấm "Chọn thư mục…".',
        onSelect: dirs => attempt(() => ctx.cmd('sessions', 'select', { dirs })),
    });

    // ---------- Issues ----------
    const issuesTitle = h('div', { class: 'issues-title' });
    const issuesList = h('ul', { class: 'issues' });
    const issuesCard = card(null, issuesTitle, issuesList);

    el.append(
        h('div', { class: 'page-head' }, h('h1', { class: 'page-title' }, 'Sessions')),
        toolbar,
        statusBox,
        h('p', { class: 'muted hint-line' },
            'Chọn 1 session để xem kiểm tra và tạo report; chọn đúng 2 session để so sánh.'),
        card(null, table.el),
        issuesCard);

    function createIssue() {
        const sev = h('span', { class: 'issue-sev' });
        const msg = h('span', { class: 'issue-msg' });
        const li = h('li', null, sev, msg);
        Object.assign(li, { __sev: sev, __msg: msg });
        return li;
    }
    function updateIssue(li, it) {
        setText(li.__sev, it.severity || '');
        li.__sev.classList.toggle('text-danger', !!it.isError);
        li.__sev.classList.toggle('accent-amber', !it.isError);
        setText(li.__msg, it.message || '');
        li.title = it.code || '';
    }

    let rowsSig = null;
    const off = ctx.subscribe('sessions', s => {
        if (!s) return;
        last = s;
        gates.sync(s);

        show(busyRow, !!s.busy);
        setText(progressText, s.progress || '');
        setText(exportText, s.exportPromptText || '');
        show(exportPanel, !!s.showExportPrompt);
        setText(statusText, s.status || '');
        show(statusText, !!s.status);
        setText(errorText, s.error || '');
        show(errorText, !!s.hasError);
        setText(pickedText, s.pickedText || '');
        show(pickedText, !!s.hasPicked);

        const rows = Array.isArray(s.rows) ? s.rows : [];
        const selected = Array.isArray(s.selectedDirs) ? s.selectedDirs : [];
        const sig = JSON.stringify(rows) + '\u0001' + selected.join('\u0002');
        // Re-render only when rows or the server selection changed, or the local checkboxes drifted from the server.
        const local = table.selected();
        const drifted = local.length !== selected.length || !selected.every(d => local.includes(d));
        if (sig !== rowsSig || drifted) {
            rowsSig = sig;
            table.update(rows, selected);
        }

        setText(issuesTitle, s.issuesTitle || '');
        const issues = Array.isArray(s.issues) ? s.issues : [];
        keyedList(issuesList, issues.map((it, i) => ({ ...it, i })), it => it.i, createIssue, updateIssue);
        show(issuesCard, !!s.hasIssues);
    });
    cleanups.push(off);

    return () => { for (const fn of cleanups.splice(0)) { try { fn(); } catch (e) { console.error(e); } } };
}
