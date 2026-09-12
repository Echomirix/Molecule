import {store} from './store';

type Listener = (msg: any) => void;

let ws: WebSocket | null = null;
let retryDelay = 1000;
const listeners = new Set<Listener>();

function url(): string {
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    return `${proto}//${location.host}/ws?token=${encodeURIComponent(store.token)}`;
}

export function connectWs(): void {
    if (!store.token || ws?.readyState === WebSocket.OPEN) return;
    ws = new WebSocket(url());

    ws.onopen = () => {
        retryDelay = 1000;
    };
    ws.onmessage = (e) => {
        try {
            const msg = JSON.parse(e.data);
            listeners.forEach((l) => l(msg));
        } catch { /* ignore */
        }
    };
    ws.onclose = () => {
        ws = null;
        // 指数退避重连
        setTimeout(() => connectWs(), retryDelay);
        retryDelay = Math.min(retryDelay * 2, 30_000);
    };
    ws.onerror = () => {
        ws?.close();
    };
}

export function onWsMessage(l: Listener): () => void {
    listeners.add(l);
    return () => listeners.delete(l);
}

export function disconnectWs(): void {
    if (ws) {
        ws.onclose = null;
        ws.close();
        ws = null;
    }
}
