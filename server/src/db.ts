import pg from 'pg';
import {config} from './config.js';

const {Pool} = pg;

export const pool = new Pool({
    connectionString: config.databaseUrl,
    max: 10,
    idleTimeoutMillis: 30_000,
});

export interface Queryable {
    query: (text: string, values?: unknown[]) => Promise<pg.QueryResult<any>>;
}

/** 事务辅助:回调内所有查询共用同一 client,异常自动回滚 */
export async function withTransaction<T>(
    fn: (client: pg.PoolClient) => Promise<T>,
): Promise<T> {
    const client = await pool.connect();
    try {
        await client.query('BEGIN');
        const result = await fn(client);
        await client.query('COMMIT');
        return result;
    } catch (err) {
        await client.query('ROLLBACK');
        throw err;
    } finally {
        client.release();
    }
}
