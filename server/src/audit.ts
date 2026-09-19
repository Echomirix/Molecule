import {pool} from './db.js';

/** 记录管理员写操作审计日志(不抛错,失败仅告警,不阻断业务) */
export async function auditLog(params: {
    adminId: string | null;
    action: string;
    targetType?: string;
    targetId?: string;
    detail?: Record<string, unknown>;
    /** 客户端 IP;取不到时为 null(middleware 的 clientIp 在无代理头时返回 null) */
    ip?: string | null;
}): Promise<void> {
    try {
        await pool.query(
            `INSERT INTO audit_logs (admin_id, action, target_type, target_id, detail, ip)
             VALUES ($1, $2, $3, $4, $5, $6)`,
            [
                params.adminId,
                params.action,
                params.targetType ?? null,
                params.targetId ?? null,
                params.detail ? JSON.stringify(params.detail) : null,
                params.ip ?? null,
            ],
        );
    } catch (err) {
        console.error('[audit] 写入审计日志失败:', err);
    }
}
