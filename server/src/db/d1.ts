import type {DbDriver, QueryResult} from '../db.js';

/**
 * Cloudflare D1 绑定的最小接口。
 *
 * 这里自己声明而不引入 @cloudflare/workers-types:那会把整套 Workers 全局类型
 * 塞进 Node 构建,而这个项目要同时跑在两种运行时上。实际用到的只有这三个成员。
 */
export interface D1PreparedStatement
{
    bind(...values: any[]): D1PreparedStatement;

    all<T>(): Promise<{ results?: T[]; meta?: { changes?: number } }>;
}

export interface D1Database
{
    prepare(sql: string): D1PreparedStatement;
    batch?<T = any>(statements: D1PreparedStatement[]): Promise<Array<{results?: T[]; meta?: {changes?: number}}>>;
}

/**
 * Cloudflare D1 驱动(SQLite)。边缘部署使用。
 *
 * 只做两处适配,其余交给"两端共用 SQL"的约定(见 db.ts 顶部):
 *   1. 占位符:$1、$2… → ?1、?2…
 *      SQLite 原生支持 ?NNN 编号参数,且同一编号多次出现共用同一个值,
 *      与 PostgreSQL 的 $n 语义一致,因此可以机械替换而不必重排参数顺序。
 *   2. 返回值:D1 给的是 {results, meta},这里归一成 {rows, rowCount}。
 *
 * 不实现 ensureDatabase:D1 的数据库在 Cloudflare 后台创建,没有对应的 SQL 入口;
 * 表结构仍由 applySchema 在启动时自动应用。
 */
export class D1Driver implements DbDriver
{
    constructor(private readonly db: D1Database)
    {
    }

    nowSql(): string
    {
        return "strftime('%Y-%m-%dT%H:%M:%fZ', 'now')";
    }

    async query<T = any>(sql: string, params: unknown[] = []): Promise<QueryResult<T>>
    {
        const stmt = params.length > 0
            ? this.db.prepare(toSqlitePlaceholders(sql)).bind(...params.map(toD1Value))
            : this.db.prepare(sql);

        const res = await stmt.all<T>();
        const rows = (res.results ?? []) as T[];
        return {
            rows,
            // UPDATE/DELETE 看 meta.changes;SELECT 没有 changes 时退回行数
            rowCount: res.meta?.changes ?? rows.length,
        };
    }

    async batch<T = any>(statements: Array<{sql: string; params?: unknown[]}>): Promise<Array<QueryResult<T>>>
    {
        if (!this.db.batch) throw new Error('D1 数据库不支持原子 batch');
        const prepared = statements.map(({sql, params = []}) => {
            const statement = this.db.prepare(params.length > 0 ? toSqlitePlaceholders(sql) : sql);
            return params.length > 0 ? statement.bind(...params.map(toD1Value)) : statement;
        });
        const results = await this.db.batch<T>(prepared);
        return results.map((result) => {
            const rows = (result.results ?? []) as T[];
            return {rows, rowCount: result.meta?.changes ?? rows.length};
        });
    }
}

/** $1 → ?1。只替换占位符形态,$ 后面必须紧跟数字,不会碰到字符串字面量里的普通美元符号 */
function toSqlitePlaceholders(sql: string): string
{
    return sql.replace(/\$(\d+)/g, '?$1');
}

/** D1 只接受基础类型,Date / boolean 需要转换 */
function toD1Value(value: unknown): any
{
    if (value instanceof Date) return value.toISOString();
    if (typeof value === 'boolean') return value ? 1 : 0;
    return value;
}
