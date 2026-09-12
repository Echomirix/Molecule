import {readFileSync} from 'node:fs';
import {join} from 'node:path';
import {pool} from './db.js';

/**
 * 应用 src/schema.sql。
 *
 * schema.sql 全部为 `IF NOT EXISTS` 幂等 DDL,可重复执行,因此:
 *  - 服务启动时自动调用(见 index.ts),容器 / 精简发布包无需任何手工迁移步骤
 *  - 也可由 `npm run migrate` 显式执行
 */
export async function applySchema(): Promise<void> {
    // 从 server 目录定位 schema.sql(dev 与编译后均以 cwd=server 运行)
    const sql = readFileSync(join(process.cwd(), 'src', 'schema.sql'), 'utf-8');
    await pool.query(sql);
}
