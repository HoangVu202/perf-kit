// SVG line chart. nice/frame/lines are adapted (copied, not shared) from PerfKit.Core HtmlReport's report script;
// event markers, the range slider and stacked areas are left out.

// The SVG namespace is an identifier, not a URL anything is fetched from.
const SVG_NS = 'http://www.w3.org/2000/svg';
const W = 1000, L = 48, R = 12, T = 14, B = 24;

const svgEl = (name, attrs, parent) => {
    const e = document.createElementNS(SVG_NS, name);
    for (const k in attrs) e.setAttribute(k, attrs[k]);
    if (parent) parent.appendChild(e);
    return e;
};
const fmt = (v, d) => v == null || Number.isNaN(Number(v)) ? '—' : Number(v).toFixed(d);

/** Rounds an axis maximum up to 1, 2, 5 or 10 × 10^n. */
export function nice(max) {
    if (!(max > 0)) return 1;
    const p = Math.pow(10, Math.floor(Math.log10(max)));
    const n = max / p;
    return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * p;
}

const pad2 = n => (n < 10 ? '0' : '') + n;
/** Wall-clock label for Unix milliseconds: HH:MM, or HH:MM:SS when the visible range is short. */
const fmtClock = (ms, fine) => {
    if (ms == null || Number.isNaN(ms)) return '—';
    const d = new Date(ms);
    return pad2(d.getHours()) + ':' + pad2(d.getMinutes()) + (fine ? ':' + pad2(d.getSeconds()) : '');
};
/** m:ss for elapsed seconds; tenths when the visible range is short. */
const fmtElapsed = (s, fine) => {
    if (s == null || Number.isNaN(s)) return '—';
    const neg = s < 0; s = Math.abs(s);
    const m = Math.floor(s / 60); const x = s - m * 60;
    const t = fine ? x.toFixed(1) : Math.floor(x).toString();
    return (neg ? '-' : '') + m + ':' + (x < 10 ? '0' : '') + t;
};

function xFormatter(timeAxis, x0, x1) {
    if (timeAxis === 'elapsed') { const fine = x1 - x0 < 20; return v => fmtElapsed(v, fine); }
    if (timeAxis) { const fine = x1 - x0 < 10 * 60 * 1000; return v => fmtClock(v, fine); }
    return v => fmt(v, 0);
}

/** Axes and grid. Returns { svg, sx, sy } mapping data → viewBox coordinates. */
function frame(host, label, x0, x1, y0, ymax, H, digits, fx) {
    const svg = svgEl('svg', { viewBox: '0 0 ' + W + ' ' + H, role: 'img', 'aria-label': label || 'Biểu đồ' }, host);
    const span = x1 - x0 || 1;
    const sx = v => L + (v - x0) / span * (W - L - R);
    const sy = v => T + (1 - (Math.min(Math.max(v, y0), ymax) - y0) / (ymax - y0)) * (H - T - B);
    for (let i = 0; i <= 4; i++) {
        const v = y0 + (ymax - y0) * i / 4, y = sy(v);
        svgEl('line', { class: 'gridline', x1: L, x2: W - R, y1: y, y2: y }, svg);
        const t = svgEl('text', { class: 'axis-label', x: L - 6, y: y + 4, 'text-anchor': 'end' }, svg);
        t.textContent = fmt(v, digits != null ? digits : (ymax - y0 < 10 ? 1 : 0));
    }
    for (let i = 0; i <= 5; i++) {
        const v = x0 + (x1 - x0) * i / 5;
        const t = svgEl('text', { class: 'axis-label', x: sx(v), y: H - 6, 'text-anchor': i === 0 ? 'start' : i === 5 ? 'end' : 'middle' }, svg);
        t.textContent = fx(v);
    }
    return { svg, sx, sy };
}

/** Closest point by x (points sorted by x). */
const nearest = (pts, xv) => {
    let lo = 0, hi = pts.length - 1;
    while (hi - lo > 1) { const m = (lo + hi) >> 1; if (pts[m][0] < xv) lo = m; else hi = m; }
    return Math.abs(pts[lo][0] - xv) <= Math.abs(pts[hi][0] - xv) ? pts[lo] : pts[hi];
};

/** Path data; a null y breaks the line so gaps in sampling stay visible. */
function pathOf(points, sx, sy) {
    let d = '', pen = false;
    for (const [x, y] of points) {
        if (y == null || Number.isNaN(y)) { pen = false; continue; }
        d += (pen ? 'L' : 'M') + sx(x).toFixed(1) + ' ' + sy(y).toFixed(1);
        pen = true;
    }
    return d;
}

function legend(host, series) {
    const lg = document.createElement('div');
    lg.className = 'chart-legend';
    for (const s of series) {
        const span = document.createElement('span');
        const i = document.createElement('i');
        i.style.background = s.color;
        span.append(i, document.createTextNode(s.name || ''));
        lg.appendChild(span);
    }
    host.appendChild(lg);
}

/**
 * lineChart(host, { series, yMax?, yMin?, timeAxis = true, height = 220, digits?, label?, legend? })
 *  - series: [{ name, color, unit, digits?, points: [[x, y|null], …] }] — x ascending; color may be a CSS var,
 *    e.g. 'var(--accent-teal)'.
 *  - timeAxis: true → x is Unix milliseconds shown as HH:MM(:SS); 'elapsed' → x is seconds shown as m:ss;
 *    false → plain numbers.
 *  - yMax fixes the top of the axis (e.g. 100 for %); otherwise it is the data max rounded up with nice().
 *  - legend: defaults to true when there is more than one series.
 * Hovering shows a crosshair and a tooltip with every series' value at the nearest x.
 * Returns { update(newOptions), destroy() }; update() merges into the previous options and redraws.
 */
export function lineChart(host, options) {
    let opt = { timeAxis: true, height: 220, ...options };
    const root = document.createElement('div');
    root.className = 'chart';
    const tip = document.createElement('div');
    tip.className = 'chart-tip';
    tip.hidden = true;
    host.appendChild(root);

    function draw() {
        root.replaceChildren();
        const H = opt.height;
        const all = (opt.series || []).map(s => ({ ...s, points: (s.points || []).filter(p => p && p[0] != null) }));
        const live = all.filter(s => s.points.some(p => p[1] != null && !Number.isNaN(p[1])));
        if (!live.length) {
            const svg = svgEl('svg', { viewBox: '0 0 ' + W + ' ' + H, role: 'img', 'aria-label': opt.label || 'Biểu đồ' }, root);
            const t = svgEl('text', { class: 'no-data', x: W / 2, y: H / 2, 'text-anchor': 'middle' }, svg);
            t.textContent = 'Chưa có dữ liệu';
            return;
        }
        let x0 = Infinity, x1 = -Infinity, ymaxData = -Infinity, yminData = Infinity;
        for (const s of live) for (const [x, y] of s.points) {
            if (x < x0) x0 = x; if (x > x1) x1 = x;
            if (y != null && !Number.isNaN(y)) { if (y > ymaxData) ymaxData = y; if (y < yminData) yminData = y; }
        }
        if (x1 === x0) x1 = x0 + 1;
        const y0 = opt.yMin != null ? opt.yMin : Math.min(0, yminData);
        const ymax = opt.yMax != null ? opt.yMax : y0 + nice((ymaxData - y0) * 1.05);
        const fx = xFormatter(opt.timeAxis, x0, x1);
        const { svg, sx, sy } = frame(root, opt.label, x0, x1, y0, ymax, H, opt.digits, fx);

        for (const s of live) {
            const p = svgEl('path', { class: 'ln', d: pathOf(s.points, sx, sy) }, svg);
            p.style.stroke = s.color;
        }
        if (opt.legend !== false && (opt.legend === true || all.length > 1)) legend(root, all);
        root.appendChild(tip);

        // Hover: crosshair plus one dot and one tooltip row per series at the nearest sample.
        const cross = svgEl('line', { class: 'cross', y1: T, y2: H - B, visibility: 'hidden' }, svg);
        const dots = live.map(s => { const c = svgEl('circle', { class: 'hover-dot', r: 4, visibility: 'hidden' }, svg); c.style.fill = s.color; return c; });
        const valid = live.map(s => s.points.filter(p => p[1] != null && !Number.isNaN(p[1])));
        svg.addEventListener('pointermove', e => {
            const r = svg.getBoundingClientRect();
            const vx = (e.clientX - r.left) / r.width * W;
            const xv = x0 + (vx - L) / (W - L - R) * (x1 - x0);
            const main = nearest(live[0].points, xv);
            tip.replaceChildren();
            live.forEach((s, i) => {
                const q = valid[i].length ? nearest(valid[i], main[0]) : null;
                const row = document.createElement('div');
                const key = document.createElement('i');
                key.style.background = s.color;
                const val = document.createElement('strong');
                const d = s.digits != null ? s.digits : opt.digits != null ? opt.digits : 1;
                val.textContent = (q ? fmt(q[1], d) : '—') + (s.unit ? ' ' + s.unit : '');
                row.append(key, val, document.createTextNode(s.name ? ' ' + s.name : ''));
                tip.appendChild(row);
                if (q) {
                    dots[i].setAttribute('cx', sx(q[0]));
                    dots[i].setAttribute('cy', sy(q[1]));
                    dots[i].setAttribute('visibility', 'visible');
                } else dots[i].setAttribute('visibility', 'hidden');
            });
            const t = document.createElement('div');
            t.className = 't';
            t.textContent = opt.timeAxis === false ? 'x = ' + fmt(main[0], 0) : (opt.timeAxis === 'elapsed' ? 't = ' : '') + xFormatter(opt.timeAxis, 0, 1)(main[0]);
            tip.appendChild(t);
            cross.setAttribute('x1', sx(main[0]));
            cross.setAttribute('x2', sx(main[0]));
            cross.setAttribute('visibility', 'visible');
            tip.hidden = false;
            // Position inside the chart box, flipped to the left near the right edge.
            const box = root.getBoundingClientRect();
            const px = e.clientX - box.left, py = e.clientY - box.top;
            const tw = tip.offsetWidth || 160;
            tip.style.left = (px + 14 + tw > box.width ? Math.max(0, px - 14 - tw) : px + 14) + 'px';
            tip.style.top = Math.max(0, py - 10) + 'px';
        });
        svg.addEventListener('pointerleave', () => {
            tip.hidden = true;
            cross.setAttribute('visibility', 'hidden');
            dots.forEach(d => d.setAttribute('visibility', 'hidden'));
        });
    }

    draw();
    return {
        update(newOptions) { opt = { ...opt, ...newOptions }; draw(); },
        destroy() { root.remove(); },
    };
}
