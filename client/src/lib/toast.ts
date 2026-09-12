import {reactive} from 'vue';

export interface ToastItem {
    id: number;
    text: string;
    type: 'info' | 'success' | 'error';
}

export const toastState = reactive<{ items: ToastItem[] }>({items: []});
let seq = 0;

export function toast(text: string, type: ToastItem['type'] = 'info', duration = 2400): void {
    const id = ++seq;
    toastState.items.push({id, text, type});
    setTimeout(() => {
        const i = toastState.items.findIndex((t) => t.id === id);
        if (i >= 0) toastState.items.splice(i, 1);
    }, duration);
}
