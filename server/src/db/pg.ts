import pg from 'pg';
import type {DbDriver, QueryResult} from '../db.js';

const {Pool} = pg;

/**
 * PostgreSQL 驱动:常驻 Node 部署使用。
 *
 * 也是本次迁移的开发/验证环境 —— 边缘版(Workers + D1)的 SQL 都先在这里跑通,
 * 因为本地没有 Cloudflare 环境可用。
 */
export class PgDriver implements DbDriver
{
    private readonly pool: pg.Pool;

    constructor(connectionString: string)
    {
        this.pool = new Pool({
            connectionString,
            max: 10,
            idleTimeoutMillis: 30_000,
        });
    }

    async query<T = any>(sql: string, params?: unknown[]): Promise<QueryResult<T>>
    {
        const res = await this.pool.query(sql, params as any[] | undefined);
        return {
            rows: res.rows as T[],
            // pg 的 rowCount 在 SELECT 时是行数,在 UPDATE/DELETE 时是影响行数
            rowCount: res.rowCount ?? 0,
        };
    }

    async close(): Promise<void>
    {
        await this.pool.end();
    }
}
