// Temporary page: the title plus the live JSON of state[page]. Proves the SSE pipe end to end until the real pages land.
import { h, card, setText } from '../ui.js';

export function mount(el, ctx) {
    const version = h('span', { class: 'muted' });
    const pre = h('pre', { class: 'json' }, 'Đang chờ dữ liệu…');
    let n = 0;
    el.append(
        h('div', { class: 'page-head' }, h('h1', { class: 'page-title' }, ctx.title), version),
        card('state.' + ctx.page, pre));
    const off = ctx.subscribe(ctx.page, data => {
        setText(pre, JSON.stringify(data, null, 2));
        setText(version, `${++n} lần cập nhật`);
    });
    return () => off();
}
