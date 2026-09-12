/** 批量导入去重:trim + 去重 + 与已有名单比对 */
export function dedupeNames(raw: string[], existingNames: Set<string>): { toAdd: string[]; skipped: number } {
    const seen = new Set<string>();
    const cleaned: string[] = [];
    for (const r of raw) {
        const t = r.trim();
        if (t && !seen.has(t)) {
            seen.add(t);
            cleaned.push(t);
        }
    }
    const toAdd = cleaned.filter((n) => !existingNames.has(n));
    return {toAdd, skipped: cleaned.length - toAdd.length};
}

/** 解析分页参数,夹紧到安全范围 */
export function clampPagination(pageRaw: unknown, pageSizeRaw: unknown, defaultSize = 20, maxSize = 100): {
    page: number;
    pageSize: number
} {
    const page = Math.max(1, Number(pageRaw) || 1);
    const pageSize = Math.min(maxSize, Math.max(1, Number(pageSizeRaw) || defaultSize));
    return {page, pageSize};
}
