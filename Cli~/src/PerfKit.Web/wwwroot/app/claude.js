// Claude drawer: the right-hand panel shown while state.claude.isOpen. Mirrors PerfKit.Desktop/Views/ClaudePanel.axaml.
// The streamed answer is plain text in a pre-wrapped block (no markdown rendering). While Claude is answering the block
// follows the newest text (including the last chunk that arrives with busy=false), unless the user scrolled up to read.
// A browser reload rebuilds everything from state,
// so the drawer reopens with the text so far and the busy row.
import { h, button, setText, show, gatedButtons, attempt } from './ui.js';

const DEBOUNCE_MS = 300;
const STICK_PX = 24; // "at the bottom" tolerance

/** Builds the drawer contents inside `drawer` (an <aside>) and keeps it in sync. Returns an unmount function. */
export function mountClaudeDrawer(drawer, { subscribe, cmd }) {
    const gates = gatedButtons();
    let last = null; // latest state.claude
    const run = action => () => cmd('claude', action);

    // ---------- Follow-up input (debounced `set`, flushed before `send`) ----------
    let pendingTimer = null, pendingValue = null, inflight = 0;
    let lastSet = Promise.resolve();
    function sendSet(value) {
        inflight++;
        lastSet = attempt(() => cmd('claude', 'set', { followUp: value })).finally(() => { inflight--; });
        return lastSet;
    }
    function queueSet(value) {
        if (pendingTimer) clearTimeout(pendingTimer);
        pendingValue = value;
        pendingTimer = setTimeout(() => { pendingTimer = null; sendSet(pendingValue); }, DEBOUNCE_MS);
    }
    async function flush() {
        if (pendingTimer) { clearTimeout(pendingTimer); pendingTimer = null; sendSet(pendingValue); }
        await lastSet;
    }
    async function send() {
        await flush();
        await cmd('claude', 'send');
    }

    // ---------- Layout ----------
    const title = h('div', { class: 'drawer-title' }, 'Claude');
    const head = h('div', { class: 'drawer-head' },
        title,
        gates.add('Mở trong Terminal', run('openTerminal'), c => c.canOpenTerminal, {
            small: true, title: 'Tiếp tục cuộc trò chuyện này trong terminal (giao diện Claude Code đầy đủ)',
        }),
        button('Đóng', run('close'), { kind: 'ghost', small: true }));

    const progressText = h('span', { class: 'claude-progress' });
    const busyRow = h('div', { class: 'row busy-row', hidden: true },
        h('span', { class: 'spinner', 'aria-hidden': 'true' }), progressText,
        button('Dừng', run('stop'), { kind: 'danger', small: true }));

    const choiceText = h('div', { class: 'banner-text' });
    const choicePanel = h('div', { class: 'banner info', hidden: true },
        choiceText,
        h('div', { class: 'row' },
            button('Tiếp tục phân tích trước', run('continuePrevious'), { kind: 'primary', small: true }),
            button('Phân tích mới', run('startNew'), { small: true })));
    const errorText = h('div', { class: 'text-danger status-line', role: 'alert', hidden: true });
    const statusText = h('div', { class: 'muted status-line' });

    const textNode = document.createTextNode('');
    const output = h('pre', { class: 'claude-text', tabindex: '0', 'aria-live': 'off', 'aria-label': 'Trả lời của Claude' }, textNode);
    let stick = true;
    output.addEventListener('scroll', () => {
        stick = output.scrollHeight - output.scrollTop - output.clientHeight <= STICK_PX;
    });

    const note = h('div', { class: 'muted small-note' }, 'Claude chỉ đọc dữ liệu và code, không sửa file nào.');
    const followUp = h('textarea', { class: 'input claude-input', rows: '2', placeholder: 'Hỏi thêm Claude...', 'aria-label': 'Hỏi thêm Claude' });
    followUp.addEventListener('input', () => queueSet(followUp.value));
    followUp.addEventListener('keydown', e => {
        if (e.key !== 'Enter' || e.shiftKey || e.isComposing) return;
        e.preventDefault();
        if (last && last.canSend) attempt(send);
    });
    const sendBtn = gates.add('Gửi', send, c => c.canSend, { kind: 'primary' });
    const inputRow = h('div', { class: 'claude-input-row' }, followUp, sendBtn);

    const body = h('div', { class: 'drawer-body claude-body' },
        busyRow, choicePanel, errorText, statusText, output, note, inputRow);
    drawer.replaceChildren(head, body);

    // ---------- Render ----------
    let shown = '';
    function renderText(text) {
        const atBottom = stick;
        if (text !== shown) {
            // Streaming only appends, so add the new tail instead of replacing the whole block.
            if (shown && text.startsWith(shown)) textNode.appendData(text.slice(shown.length));
            else textNode.data = text;
            shown = text;
        }
        if (atBottom) output.scrollTop = output.scrollHeight;
    }

    const off = subscribe('claude', c => {
        const open = !!(c && c.isOpen);
        const wasHidden = drawer.hidden;
        show(drawer, open);
        if (!c) return;
        last = c;
        gates.sync(c);
        if (!open) return;
        if (wasHidden) stick = true; // a freshly opened drawer starts at the newest text

        setText(title, c.title || 'Claude');
        show(busyRow, !!c.busy);
        setText(progressText, c.progress || '');
        setText(choiceText, c.choiceText || '');
        show(choicePanel, !!c.hasChoice);
        setText(errorText, c.error || '');
        show(errorText, !!c.hasError);
        setText(statusText, c.status || '');
        show(statusText, !!c.status);
        renderText(c.text || '');

        if (!pendingTimer && inflight === 0) {
            const v = c.followUp == null ? '' : String(c.followUp);
            if (followUp.value !== v) followUp.value = v;
        }
    });

    return () => {
        off();
        if (pendingTimer) clearTimeout(pendingTimer);
    };
}
