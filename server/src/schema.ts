import {readFileSync} from 'node:fs';
import {join} from 'node:path';
import {pool} from './db.js';

/** 判定 schema 是否已应用的标记表:它存在即视为表结构就绪 */
const MARKER_TABLE = 'admins';

/**
 * 应用 src/schema.sql。
 *
 * schema.sql 全部为 `IF NOT EXISTS` 幂等 DDL,可重复执行,但**需要 DDL 权限**:
 * PostgreSQL 15+ 起 `public` schema 默认不再向普通角色授予 CREATE。
 * 因此启动流程走 ensureSchema():表已存在时不会执行任何 DDL。
 */
export async function applySchema(): Promise<void> {
    // 从 server 目录定位 schema.sql(dev 与编译后均以 cwd=server 运行)
    const sql = readFileSync(join(process.cwd(), 'src', 'schema.sql'), 'utf-8');
    await pool.query(sql);
}

/**
 * schema 是否已应用。
 *
 * 只查系统目录(to_regclass),不触碰任何表、也不需要 DDL 权限,
 * 因此在"账号无权建表、但表结构已由 DBA 手工迁移"的部署里同样能通过。
 */
export async function isSchemaApplied(): Promise<boolean> {
    const {rows} = await pool.query(`SELECT to_regclass($1) IS NOT NULL AS applied`, [
        `public.${MARKER_TABLE}`,
    ]);
    return rows[0]?.applied === true;
}

/**
 * 启动流程使用:已应用则跳过(不执行 DDL,因而不需要 DDL 权限),
 * 未应用才应用一次。返回是否真的执行了 schema.sql。
 */
export async function ensureSchema(): Promise<boolean> {
    if (await isSchemaApplied()) return false;
    await applySchema();
    return true;
}
