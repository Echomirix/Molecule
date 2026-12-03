/**
 * 复制文本到剪贴板。
 *
 * navigator.clipboard 只在**安全上下文(secure context)**下提供:HTTPS 或 localhost。
 * 实际部署常用 http://<内网IP>:端口 访问,此时 navigator.clipboard 为 undefined,
 * 直接写 `navigator.clipboard.writeText(...)` 会抛
 * "Cannot read properties of undefined (reading 'writeText')"。
 * 因此这里在不可用时降级到 document.execCommand('copy') 的临时 textarea 方案。
 *
 * @returns 是否复制成功(调用方据此给用户提示)
 */
export async function copyText(text: string): Promise<boolean> {
    // 1) 现代 API(仅安全上下文提供)
    if (navigator.clipboard?.writeText) {
        try {
            await navigator.clipboard.writeText(text);
            return true;
        } catch {
            /* 非安全上下文之外的原因(如权限被拒),继续尝试降级方案 */
        }
    }

    // 2) 降级:临时 textarea + execCommand,在所有主流浏览器上仍然可用
    try {
        const ta = document.createElement('textarea');
        ta.value = text;
        ta.setAttribute('readonly', '');
        // 固定在视口内但不可见,避免触发页面滚动
        ta.style.position = 'fixed';
        ta.style.top = '0';
        ta.style.left = '0';
        ta.style.width = '1px';
        ta.style.height = '1px';
        ta.style.opacity = '0';
        ta.style.pointerEvents = 'none';
        document.body.appendChild(ta);
        ta.select();
        ta.setSelectionRange(0, text.length);
        const ok = document.execCommand('copy');
        document.body.removeChild(ta);
        return ok;
    } catch {
        return false;
    }
}
