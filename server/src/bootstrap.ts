import {pool} from './db.js';
import {config} from './config.js';
import {hashPassword} from './crypto.js';

/**
 * 首次启动时创建初始管理员(仅在 admins 表为空时执行)。
 *
 * 单独抽成一个模块,是因为两种入口都需要它,而且触发时机完全不同:
 *   - Node 常驻:进程启动时调用一次(见 index.ts 的 start)
 *   - Workers:没有"启动"这一事件,只能在首个请求时补(见 worker.ts)
 * 两边必须行为一致,否则边缘部署会出现"表建好了却登不进去"。
 *
 * 幂等:已存在管理员时直接返回,不查询密码也不需要 DDL 权限。
 */
export async function ensureInitialAdmin(): Promise<void> {
    const {rows} = await pool.query(`SELECT CAST(count(*) AS INTEGER) AS c
                                     FROM admins`);
    if (rows[0].c > 0) return;

    const hash = await hashPassword(config.adminInitPass);

    // id 必须由应用层生成 —— 两个数据库在这里的行为并不一致:
    //   PostgreSQL:admins.id uuid PRIMARY KEY DEFAULT gen_random_uuid(),省略即自动生成
    //   SQLite/D1:admins.id TEXT PRIMARY KEY 没有默认值,而且**允许为 NULL**
    //             (SQLite 只有 INTEGER PRIMARY KEY 才是 rowid 的别名并自增)
    // 漏传的后果很隐蔽:登录仍然成功(/login 只按 username 查),但之后每个走
    // requireAdmin 的请求都会查 WHERE id = $1 找不到这一行 —— 表现为"账号不存在",
    // 改密码、教师管理、仪表盘全部不可用。
    const id = crypto.randomUUID();
    await pool.query(
        `INSERT INTO admins (id, username, password_hash, must_change_password)
         VALUES ($1, $2, $3, true)`,
        [id, config.adminInitUser, hash],
    );
    console.log(`[init] 已创建初始管理员: ${config.adminInitUser}(首次登录需改密)`);
}
