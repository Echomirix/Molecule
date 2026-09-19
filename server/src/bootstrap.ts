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
    await pool.query(
        `INSERT INTO admins (username, password_hash, must_change_password)
         VALUES ($1, $2, true)`,
        [config.adminInitUser, hash],
    );
    console.log(`[init] 已创建初始管理员: ${config.adminInitUser}(首次登录需改密)`);
}
