/**
 * 数据访问门面。
 *
 * 业务代码统一通过 `pool.query(sql, params)` 访问数据库,由入口注入具体驱动:
 *   - Node(常驻部署)   → PgDriver,PostgreSQL(见 db/pg.ts)
 *   - Workers(边缘部署) → D1Driver,Cloudflare D1 / SQLite(见 db/d1.ts)
 *
 * 保留 `pool` 这个名字与 `query(sql, params)` 这个签名,是为了让 services 层
 * 完全不需要知道自己跑在哪种运行时上 —— 迁移时它们一行都不用改。
 *
 * 两端共用的 SQL 必须遵守以下约定,否则同一条语句只有一边能跑:
 *   1. 占位符统一写 $1、$2…;D1 驱动会机械转成 SQLite 的编号参数 ?1、?2…
 *   2. 时间一律由应用层算好作为参数传入,不在 SQL 里写 now() / interval
 *   3. 类型转换写 CAST(x AS INTEGER),不用 PostgreSQL 专有的 :: 语法
 *   4. 数组参数展开成 IN ($1,$2,…),不用 ANY($n::type[])
 * 这些约定在迁移时逐条落实(见各 service 的 SQL)。
 */

export interface QueryResult<T = any> {
    rows: T[];
    rowCount: number;
}

export interface DbDriver {
    query<T = any>(sql: string, params?: unknown[]): Promise<QueryResult<T>>;

    /** 释放连接池(Node 优雅退出用;D1 没有常驻连接,可不实现) */
    close?(): Promise<void>;
}

let driver: DbDriver | null = null;

/** 注入驱动。入口处调用一次:Node 用 PgDriver,Worker 用 D1Driver */
export function setDbDriver(d: DbDriver): void {
    driver = d;
}

function requireDriver(): DbDriver {
    if (!driver) throw new Error('数据库驱动未初始化:入口需先调用 setDbDriver()');
    return driver;
}

/** 查询入口(签名与原先的 pg Pool 一致,因此调用方无需改动) */
export const pool = {
    query: <T = any>(sql: string, params?: unknown[]) => requireDriver().query<T>(sql, params),
};

/** 关闭数据库连接(Node 优雅退出时调用) */
export async function closeDb(): Promise<void> {
    await driver?.close?.();
}
