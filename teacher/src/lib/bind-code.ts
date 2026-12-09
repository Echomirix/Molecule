const BIND_CODE_PATTERN = /^[0-9a-f]{64}$/i;

/** 从管理员绑定二维码内容中提取 64 位十六进制绑定码。 */
export function parseBindCode(text: string, currentOrigin?: string): string | null {
  const value = text.trim();
  if (BIND_CODE_PATTERN.test(value)) return value.toLowerCase();
  if (!value) return null;

  try {
    const data: unknown = JSON.parse(value);
    if (data && typeof data === 'object' && !Array.isArray(data)) {
      const payload = data as {type?: unknown; token?: unknown; bind?: unknown; code?: unknown};
      const token = payload.token ?? payload.bind ?? payload.code;
      if (payload.type === 'teacher-bind' && typeof token === 'string' && BIND_CODE_PATTERN.test(token)) {
        return token.toLowerCase();
      }
      return null;
    }
  } catch {
    // 非 JSON 内容继续按 URL 解析。
  }

  if (!currentOrigin) return null;
  try {
    const url = new URL(value, currentOrigin);
    if (url.origin !== currentOrigin) return null;
    const token = url.searchParams.get('bind');
    return token && BIND_CODE_PATTERN.test(token) ? token.toLowerCase() : null;
  } catch {
    return null;
  }
}
