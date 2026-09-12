import {pool} from './db.js';
import {applySchema} from './schema.js';

/** 手动迁移入口。注意:服务启动时也会自动应用 schema(见 index.ts)。 */
async function migrate(): Promise<void> {
    await applySchema();
    console.log('[migrate] schema 已应用');
    await pool.end();
}

migrate().catch((err) => {
    console.error('[migrate] 失败:', err);
    process.exit(1);
});
