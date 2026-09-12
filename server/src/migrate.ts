import {readFileSync} from 'node:fs';
import {join} from 'node:path';
import {pool} from './db.js';

async function migrate(): Promise<void> {
    // 从 server 目录定位 schema.sql(dev 与编译后均以 cwd=server 运行)
    const sql = readFileSync(join(process.cwd(), 'src', 'schema.sql'), 'utf-8');
    await pool.query(sql);
    console.log('[migrate] schema 已应用');
    await pool.end();
}

migrate().catch((err) => {
    console.error('[migrate] 失败:', err);
    process.exit(1);
});
