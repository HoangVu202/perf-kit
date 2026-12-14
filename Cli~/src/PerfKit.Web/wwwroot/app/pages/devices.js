// Devices page: adb status, connected phones (USB / WiFi), WiFi pairing, session listing / pull / delete on the phone,
// and a live CPU/GPU chart for the selected phone. Mirrors PerfKit.Desktop/Views/DevicesPage.axaml.
// Every action is a server command; the page only renders state.devices. Deleting on the phone always goes through
// the server's confirm panel (askDelete… → confirmDelete / cancelDelete).
import { h, button, card, field, input, metric, statusDot, setText, show, keyedList, fmtNum, attempt } from '../ui.js';
import { dataTable } from '../table.js';
import { lineChart } from '../chart.js';
import { qs } from '../api.js';

const POLL_MS = 5000;
const DEBOUNCE_MS = 400;

export function mount(el, ctx) {
    const cleanups = [];
    let last = null; // latest state.devices

    // ---------- Debounced `set` (Package ID, WiFi fields) ----------
    const pending = new Map(); // arg name → { timer, value }
    let lastSet = Promise.resolve();
    function sendSet(name, value) {
        lastSet = attempt(() => ctx.cmd('devices', 'set', { [name]: value }));
        return lastSet;
    }
    function queueSet(name, value) {
        const p = pending.get(name);
        if (p) clearTimeout(p.timer);
        pending.set(name, { value, timer: setTimeout(() => { pending.delete(name); sendSet(name, value); }, DEBOUNCE_MS) });
    }
    /** Sends any debounced value now, and waits for the last `set`, so an action never runs on stale fields. */
    async function flush() {
        for (const [name, p] of [...pending]) { clearTimeout(p.timer); pending.delete(name); sendSet(name, p.value); }
        await lastSet;
    }
    cleanups.push(() => { for (const p of pending.values()) clearTimeout(p.timer); pending.clear(); });

    const run = (action, args) => async () => { await flush(); await ctx.cmd('devices', action, args || {}); };

    /** A text input bound to a `set` argument; never overwritten while the user is typing in it. */
    function boundInput(name, placeholder, attrs = {}) {
        const el = input({ placeholder, onInput: v => queueSet(name, v), attrs });
        el.addEventListener('blur', () => { const p = pending.get(name); if (p) { clearTimeout(p.timer); pending.delete(name); sendSet(name, p.value); } });
        return el;
    }
    /** Shows the server value unless the user is typing in `el` or a debounced value for `name` is still queued. */
    function syncInput(el, name, value) {
        if (document.activeElement === el || pending.has(name)) return;
        const v = value == null ? '' : String(value);
        if (el.value !== v) el.value = v;
    }

    // Buttons whose enabled state follows `canAct`. button() restores its own disabled flag after a click settles,
    // so re-apply the server state once it has.
    const actButtons = [];
    function actButton(label, fn, opts) {
        const b = button(label, () => fn().finally(() => setTimeout(syncEnabled, 0)), opts);
        actButtons.push(b);
        return b;
    }
    function syncEnabled() {
        const can = !!(last && last.canAct);
        for (const b of actButtons) if (!b.classList.contains('busy')) b.disabled = !can;
    }

    // ---------- adb missing ----------
    const adbMsg = h('div', { class: 'banner-text' });
    const adbBanner = h('div', { class: 'banner warn', role: 'alert', hidden: true },
        adbMsg,
        h('div', { class: 'row' },
            button('Mở Cài đặt', () => ctx.go('settings')),
            button('Thử lại', () => ctx.cmd('devices', 'retry'))));

    // ---------- Device cards ----------
    const deviceList = h('div', { class: 'device-list' });
    const noDevices = h('p', { class: 'muted', hidden: true },
        'Chưa thấy máy nào. Cắm cáp USB và bật USB debugging, hoặc kết nối qua WiFi bên dưới.');

    function createDevice(d) {
        const dot = statusDot('muted');
        const model = h('span', { class: 'device-model' });
        const conn = h('span', { class: 'chip' });
        const stateText = h('span', { class: 'device-state' });
        const serial = h('div', { class: 'device-serial mono muted' });
        const hint = h('div', { class: 'device-hint' });
        const host = h('div', { class: 'device-host muted' });
        const wifiBtn = button('Chuyển sang WiFi', () => ctx.cmd('devices', 'switchToWifi', { serial: node.__serial }), { small: true });
        const offBtn = button('Ngắt', () => ctx.cmd('devices', 'disconnect', { serial: node.__serial }), { small: true });
        const node = h('div', { class: 'device-card', role: 'button', tabindex: '0' },
            h('div', { class: 'device-top' }, dot, model, conn),
            h('div', { class: 'device-line' }, stateText),
            serial, hint, host,
            h('div', { class: 'row device-actions' }, wifiBtn, offBtn));
        Object.assign(node, { __dot: dot, __model: model, __conn: conn, __state: stateText, __serialEl: serial, __hint: hint, __host: host, __wifi: wifiBtn, __off: offBtn });
        const select = () => { if (last && last.selectedSerial !== node.__serial) attempt(() => ctx.cmd('devices', 'selectDevice', { serial: node.__serial })); };
        node.addEventListener('click', e => { if (!e.target.closest('button')) select(); });
        node.addEventListener('keydown', e => {
            if ((e.key === 'Enter' || e.key === ' ') && e.target === node) { e.preventDefault(); select(); }
        });
        return node;
    }
    function updateDevice(node, d) {
        node.__serial = d.serial;
        const ready = d.state === 'Sẵn sàng';
        node.__dot.setKind(ready ? 'ok' : d.state === 'Offline' ? 'danger' : 'warn');
        node.__dot.title = d.state || '';
        setText(node.__model, d.model || d.serial);
        setText(node.__conn, d.isWifi ? 'Wi-Fi' : 'USB');
        node.__conn.classList.toggle('wifi', !!d.isWifi);
        setText(node.__state, [d.state, d.connection].filter(Boolean).join('  '));
        setText(node.__serialEl, d.serial);
        setText(node.__hint, d.hint || '');
        show(node.__hint, !!d.hint);
        setText(node.__host, d.hostStatus || '');
        show(node.__host, !!d.hasHostStatus);
        show(node.__wifi, !!d.canSwitchToWifi);
        show(node.__off, !!d.canDisconnect);
        const sel = last && last.selectedSerial === d.serial;
        node.classList.toggle('selected', !!sel);
        node.setAttribute('aria-pressed', sel ? 'true' : 'false');
    }

    // ---------- WiFi ----------
    const pairEndpoint = boundInput('pairEndpoint', '192.168.1.23:37123');
    const pairCode = boundInput('pairCode', '123456', { maxlength: '6', inputmode: 'numeric', class: 'input code-input' });
    const connectEndpoint = boundInput('connectEndpoint', '192.168.1.23:5555');
    const autoReconnect = h('input', {
        type: 'checkbox',
        onChange: () => attempt(() => ctx.cmd('devices', 'set', { autoReconnectWifi: autoReconnect.checked })),
    });
    const remembered = h('p', { class: 'muted', hidden: true });
    const wifiDetailsText = h('pre', { class: 'json wifi-details' });
    const wifiDetails = h('details', { class: 'sub-details', hidden: true }, h('summary', null, 'Chi tiết adb'), wifiDetailsText);
    const wifiBox = h('details', { class: 'card wifi-card' },
        h('summary', { class: 'label' }, 'Kết nối qua WiFi'),
        h('div', { class: 'stack wifi-body' },
            h('p', { class: 'muted' },
                'Cách 1 (mọi Android): cắm USB, bấm "Chuyển sang WiFi" ở dòng máy phía trên, xong có thể rút cáp. ' +
                'Cách 2 (Android 11+): trên điện thoại vào Tuỳ chọn nhà phát triển → Gỡ lỗi không dây → Ghép đôi thiết bị ' +
                'bằng mã ghép nối, nhập IP:port và mã ở dưới, rồi kết nối bằng IP:port của Gỡ lỗi không dây. ' +
                'PC và điện thoại phải cùng mạng.'),
            h('div', { class: 'form-row' },
                field('IP:port ghép đôi', pairEndpoint),
                field('Mã ghép đôi', pairCode),
                actButton('Ghép đôi', run('pair'))),
            h('div', { class: 'form-row' },
                field('IP:port kết nối', connectEndpoint),
                actButton('Kết nối', run('connect'))),
            h('label', { class: 'check' }, autoReconnect, 'Tự kết nối lại máy đã kết nối khi mở app'),
            remembered,
            wifiDetails));

    // Remembered WiFi phones: reconnect now (the app also does it once at start), failures say what to do.
    const reconnectText = h('span', { class: 'muted' });
    const reconnectRow = h('div', { class: 'row reconnect-row', hidden: true },
        actButton('Kết nối lại máy WiFi', run('reconnect'), { small: true }), reconnectText);
    const devicesCard = card('Máy Android đang kết nối', deviceList, noDevices, reconnectRow);

    // ---------- Live chart ----------
    const gpuTile = metric('GPU bận', '—', { unit: '%', accent: 'teal' });
    const cpuTile = metric('CPU tổng', '—', { unit: '%', accent: 'blue' });
    const mhzTile = metric('Xung GPU', '—', { unit: 'MHz', accent: 'violet' });
    const chartHost = h('div', { class: 'chart-host' });
    const chartMsg = h('p', { class: 'muted chart-msg' });
    const chartTitle = h('span');
    const chartCard = card(chartTitle,
        h('div', { class: 'tiles' }, gpuTile, cpuTile, mhzTile),
        chartMsg, chartHost);
    let chart = null;
    let chartSerial = null;
    let pollSeq = 0;
    let pollTimer = null;

    function lastValue(rows, i) {
        for (let k = rows.length - 1; k >= 0; k--) { const v = rows[k][i]; if (v != null && !Number.isNaN(Number(v))) return Number(v); }
        return null;
    }
    function renderStats(rows) {
        gpuTile.set(fmtNum(lastValue(rows, 2)));
        cpuTile.set(fmtNum(lastValue(rows, 1)));
        mhzTile.set(fmtNum(lastValue(rows, 3)));
        const has = rows.length > 0;
        show(chartHost, has);
        show(chartMsg, !has);
        if (!has) { setText(chartMsg, 'Chưa có số liệu — số liệu xuất hiện khi game đang đo'); return; }
        const series = [
            { name: 'GPU bận %', color: 'var(--accent-teal)', unit: '%', points: rows.map(r => [r[0], r[2]]) },
            { name: 'CPU tổng %', color: 'var(--accent-blue)', unit: '%', points: rows.map(r => [r[0], r[1]]) },
        ];
        if (chart) chart.update({ series });
        else chart = lineChart(chartHost, { series, yMax: 100, timeAxis: true, label: 'CPU và GPU của máy' });
    }
    async function poll() {
        const serial = chartSerial;
        const seq = ++pollSeq;
        if (!serial) return;
        let res;
        try { res = await ctx.get('/api/hoststats' + qs({ serial, minutes: 5 })); }
        catch (err) {
            if (seq !== pollSeq) return;
            renderStats([]);
            setText(chartMsg, 'Không đọc được số liệu: ' + (err.message || err));
            return;
        }
        if (seq !== pollSeq || serial !== chartSerial) return;
        renderStats(res && Array.isArray(res.rows) ? res.rows : []);
    }
    function setChartDevice(d) {
        const serial = d ? d.serial : null;
        setText(chartTitle, d ? 'CPU / GPU · ' + (d.model || d.serial) + ' · 5 phút gần nhất' : 'CPU / GPU');
        show(chartCard, !!d);
        if (serial === chartSerial) return;
        chartSerial = serial;
        pollSeq++; // drop answers for the previous device
        renderStats([]);
        if (serial) poll();
    }
    pollTimer = setInterval(() => { if (chartSerial && !document.hidden) poll(); }, POLL_MS);
    cleanups.push(() => { clearInterval(pollTimer); pollSeq++; if (chart) chart.destroy(); });

    // ---------- Sessions ----------
    const packageId = boundInput('packageId', 'com.company.game');
    const pendingDeleteText = h('div', { class: 'banner-text' });
    const confirmPanel = h('div', { class: 'banner danger', role: 'alert', hidden: true },
        pendingDeleteText,
        h('div', { class: 'row' },
            button('Xoá trên máy', () => ctx.cmd('devices', 'confirmDelete'), { kind: 'danger' }),
            button('Thôi', () => ctx.cmd('devices', 'cancelDelete'))));

    let serverSelected = new Set();
    const table = dataTable({
        columns: [
            { key: 'relativePath', label: 'Session', format: v => h('span', { class: 'mono' }, v || '') },
            {
                key: 'localText', label: 'Trên PC', width: '90px',
                format: v => v ? h('span', { class: 'text-ok' }, v) : '',
                sortValue: r => (r.isLocal ? 1 : 0),
            },
            { key: 'check', label: 'Kiểm tra' },
        ],
        rowKey: 'relativePath',
        selectable: 'multi',
        empty: 'Chưa có session. Nhập Package ID rồi bấm "Liệt kê session".',
        onSelect: keys => {
            const want = new Set(keys);
            const rows = (last && last.sessions) || [];
            for (const r of rows) {
                const on = want.has(r.relativePath);
                if (on !== serverSelected.has(r.relativePath)) {
                    attempt(() => ctx.cmd('devices', 'selectSession', { relativePath: r.relativePath, selected: on }));
                }
            }
            serverSelected = want;
        },
    });

    const sessionsCard = card('Session trên máy',
        h('div', { class: 'form-row' },
            field('Package ID', packageId),
            actButton('Liệt kê session', run('list'), { kind: 'primary' }),
            actButton('Pull đã chọn', run('pullSelected')),
            actButton('Pull tất cả mới', run('pullAllNew'))),
        h('div', { class: 'row cleanup-row' },
            h('span', { class: 'muted' }, 'Dọn máy test:'),
            actButton('Xoá trên máy (đã chọn)', run('askDeleteSelected'), { kind: 'danger' }),
            actButton('Xoá trên máy tất cả đã pull', run('askDeleteAllPulled'), { kind: 'danger' })),
        confirmPanel,
        table.el);

    // ---------- Progress / status / error ----------
    const progressText = h('span');
    const busyRow = h('div', { class: 'row busy-row', hidden: true },
        h('span', { class: 'spinner', 'aria-hidden': 'true' }), progressText,
        button('Huỷ', () => ctx.cmd('devices', 'cancel'), { small: true }));
    const statusText = h('div', { class: 'status-line' });
    const errorText = h('div', { class: 'text-danger status-line', role: 'alert', hidden: true });
    const statusBox = h('div', { class: 'stack status-box' }, busyRow, statusText, errorText);

    // ---------- Checks ----------
    const checksList = h('ul', { class: 'checks' });
    const checksCard = card('Kết quả kiểm tra sau khi pull', checksList);

    const okBlock = h('div', { hidden: true }, devicesCard, chartCard, wifiBox, sessionsCard);
    el.append(
        h('div', { class: 'page-head' }, h('h1', { class: 'page-title' }, 'Thiết bị')),
        adbBanner,
        okBlock,
        statusBox,
        checksCard);

    // ---------- Render ----------
    const off = ctx.subscribe('devices', d => {
        if (!d) return;
        last = d;
        setText(adbMsg, d.adbMessage || '');
        show(adbBanner, !!d.adbMissing);
        show(okBlock, !!d.adbOk);

        const devices = Array.isArray(d.devices) ? d.devices : [];
        keyedList(deviceList, devices, x => x.serial, createDevice, updateDevice);
        show(noDevices, !!d.noDevices);
        setChartDevice(devices.find(x => x.serial === d.selectedSerial) || null);

        syncInput(pairEndpoint, 'pairEndpoint', d.pairEndpoint);
        syncInput(pairCode, 'pairCode', d.pairCode);
        syncInput(connectEndpoint, 'connectEndpoint', d.connectEndpoint);
        autoReconnect.checked = !!d.autoReconnectWifi;
        setText(remembered, d.rememberedWifiText || '');
        show(remembered, !!d.hasRememberedWifi);
        setText(reconnectText, d.rememberedWifiText || '');
        show(reconnectRow, !!d.hasRememberedWifi);
        setText(wifiDetailsText, d.wifiDetails || '');
        show(wifiDetails, !!d.hasWifiDetails);

        syncInput(packageId, 'packageId', d.packageId);
        setText(pendingDeleteText, d.pendingDeleteText || '');
        show(confirmPanel, !!d.hasPendingDelete);

        const sessions = Array.isArray(d.sessions) ? d.sessions : [];
        const selected = sessions.filter(s => s.isSelected).map(s => s.relativePath);
        serverSelected = new Set(selected);
        table.update(sessions, selected);

        show(busyRow, !!d.busy);
        setText(progressText, d.progress || '');
        setText(statusText, d.status || '');
        show(statusText, !!d.status);
        setText(errorText, d.error || '');
        show(errorText, !!d.hasError);

        const checks = Array.isArray(d.checks) ? d.checks : [];
        keyedList(checksList, checks.map((text, i) => ({ i, text })), c => c.i,
            () => h('li'), (li, c) => setText(li, c.text));
        show(checksCard, !!(d.adbOk && d.hasChecks));

        syncEnabled();
    });
    cleanups.push(off);

    return () => { for (const fn of cleanups.splice(0)) { try { fn(); } catch (e) { console.error(e); } } };
}
