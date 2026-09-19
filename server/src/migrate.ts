// .env 的加载移到入口第一行(config.ts 不再 import dotenv —— 它读 fs,Workers 没有)
import 'dotenv/config';
import {closeDb, ensureDatabase, setDbDriver} from './db.js';
import {PgDriver} from './db/pg.js';
import {config} from './config.js';
import {applySchema} from './schema.js';

// 独立入口,同样需要先注入数据库驱动(与 index.ts 一致:Node 侧固定用 PostgreSQL)
setDbDriver(new PgDriver(config.databaseUrl));

/** 手动迁移入口。注意:服务启动时也会自动应用 schema(见 index.ts)。 */
async function migrate(): Promise<void> {
    await ensureDatabase(); // 库不存在时先建库
    await applySchema();
    console.log('[migrate] schema 已应用');
    await closeDb();
}

migrate().catch((err) => {
    console.error('[migrate] 失败:', err);
    process.exit(1);
});
