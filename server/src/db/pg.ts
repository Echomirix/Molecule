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
    private readonly connectionString: string;

    constructor(connectionString: string)
    {
        this.connectionString = connectionString;
        this.pool = new Pool({
            connectionString,
            max: 10,
            idleTimeoutMillis: 30_000,
        });
    }

    nowSql(): string
    {
        return 'clock_timestamp()';
    }

    /**
     * 确保目标数据库存在,不存在则自动创建 —— 部署时省掉手工 `createdb` 的一步。
     *
     * 判定依据是 PostgreSQL 的错误码 3D000(invalid_catalog_name,即库不存在),
     * 而不是"连接失败就建库":后者会把网络不通、认证失败、权限不足统统误判为缺库,
     * 进而抛出更难定位的错误。
     */
    async ensureDatabase(): Promise<void>
    {
        try
        {
            await this.pool.query('SELECT 1');
            return; // 库已存在
        }
        catch (err: any)
        {
            if (err?.code !== '3D000') throw err;
        }

        const {database, adminUrl} = this.splitDatabaseUrl();
        console.log(`[init] 数据库 ${database} 不存在,尝试自动创建`);

        const admin = new Pool({connectionString: adminUrl, max: 1});
        try
        {
            // CREATE DATABASE 不接受参数占位符,只能拼标识符 ——
            // 因此用双引号包裹并转义内部双引号,避免库名里的特殊字符造成注入或语法错误。
            await admin.query(`CREATE DATABASE "${database.replace(/"/g, '""')}"`);
            console.log(`[init] 已创建数据库 ${database}`);
        }
        catch (err: any)
        {
            // 42P04 = duplicate_database:多实例并发启动时另一个刚建好,不算失败
            if (err?.code === '42P04') return;

            const hint = err?.code === '42501'
                ? '当前数据库账号没有建库权限(CREATEDB),请用超级用户执行 CREATE DATABASE,或给账号授权。'
                : '请用超级用户手工创建该数据库,或在 .env 里设 AUTO_MIGRATE=0 跳过自动创建。';
            throw new Error(`自动创建数据库失败:${err?.message ?? err}(${hint})`);
        }
        finally
        {
            await admin.end().catch(() => undefined);
        }
    }

    /** 从连接串拆出库名,并构造一个指向维护库 postgres 的连接串(任何实例都有) */
    private splitDatabaseUrl(): { database: string; adminUrl: string }
    {
        const url = new URL(this.connectionString);
        const database = decodeURIComponent(url.pathname.replace(/^\//, ''));
        if (!database) throw new Error('DATABASE_URL 中没有数据库名,无法自动创建');

        url.pathname = '/postgres';
        return {database, adminUrl: url.toString()};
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

    async batch<T = any>(statements: Array<{sql: string; params?: unknown[]}>): Promise<Array<QueryResult<T>>>
    {
        const client = await this.pool.connect();
        try
        {
            await client.query('BEGIN');
            const results: Array<QueryResult<T>> = [];
            for (const {sql, params} of statements)
            {
                const result = await client.query(sql, params as any[] | undefined);
                results.push({rows: result.rows as T[], rowCount: result.rowCount ?? 0});
            }
            await client.query('COMMIT');
            return results;
        }
        catch (error)
        {
            await client.query('ROLLBACK').catch(() => undefined);
            throw error;
        }
        finally
        {
            client.release();
        }
    }

    async close(): Promise<void>
    {
        await this.pool.end();
    }
}
