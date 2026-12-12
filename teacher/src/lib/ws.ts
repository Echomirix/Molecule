import {store} from './store';

type Listener = (msg: any) => void;

let ws: WebSocket | null = null;
let retryDelay = 5000;
let retryAfter = 0;
const listeners = new Set<Listener>();

function url(): string {
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    return `${proto}//${location.host}/ws?token=${encodeURIComponent(store.token)}`;
}

export function wsConnected(): boolean {
    return ws?.readyState === WebSocket.OPEN;
}

// 仅在队列请求成功且服务端支持推送时尝试，不单独启动重连定时器。
export function connectWs(): void {
    if (!store.token || ws || Date.now() < retryAfter) return;
    const socket = new WebSocket(url());
    ws = socket;

    socket.onopen = () => {
        if (ws !== socket) return;
        retryDelay = 5000;
        startPing();
    };
    socket.onmessage = (e) => {
        if (ws !== socket) return;
        try {
            const msg = JSON.parse(e.data);
            if (msg?.type === 'pong') return; // 心跳回包,不转发给业务
            listeners.forEach((l) => l(msg));
        } catch { /* ignore */
        }
    };
    socket.onclose = () => {
        if (ws !== socket) return;
        stopPing();
        ws = null;
        // 指数退避重连
        retryAfter = Date.now() + retryDelay;
        retryDelay = Math.min(retryDelay * 2, 60_000);
    };
    socket.onerror = () => {
        socket.close();
    };
}

/** 心跳定时器:连接建立后启动,断开/主动断连时清除 */
let pingTimer: ReturnType<typeof setInterval> | null = null;

/**
 * 30 秒一次应用层 ping(服务端 handleCConnection 回 pong)。
 * 作用是让中间链路(NAT / 代理 / CDN)的空闲计时器重置,避免连接被静默掐断 ——
 * 教室呼叫是低频事件,WS 经常长时间没有业务数据。服务端侧另有协议层 Ping 兜底。
 */
function startPing(): void {
    stopPing();
    pingTimer = setInterval(() => {
        if (ws?.readyState === WebSocket.OPEN) ws.send(JSON.stringify({type: 'ping'}));
    }, 30_000);
}

function stopPing(): void {
    if (pingTimer !== null) {
        clearInterval(pingTimer);
        pingTimer = null;
    }
}

export function onWsMessage(l: Listener): () => void {
    listeners.add(l);
    return () => listeners.delete(l);
}

export function disconnectWs(): void {
    stopPing();
    if (ws) {
        ws.onclose = null;
        ws.close();
        ws = null;
    }
}
