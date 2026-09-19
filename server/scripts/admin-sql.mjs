/**
 * 生成一条"插入管理员"的 SQL。
 *
 * 为什么需要它:密码哈希是 PBKDF2,没法用纯 SQL 写出来,必须先在应用层算好 ——
 * 因此系统里没有"创建管理员"的接口时,手工加账号唯一的路就是这条。
 * 两种部署都用得上:PostgreSQL 走 psql,D1 走 wrangler d1 execute。
 *
 * 用法(需先 npm run build):
 *   node scripts/admin-sql.mjs <用户名> <密码>
 *
 * 产出是一条可复制的 INSERT 语句,例如:
 *   node scripts/admin-sql.mjs admin2 'Str0ngPass' > insert.sql
 *   npx wrangler d1 execute molecule --remote --file=insert.sql
 *   或把输出直接粘到 Cloudflare 控制台的 D1 查询界面
 */
import {hashPassword} from '../dist/crypto.js';

const [username, password] = process.argv.slice(2);

if (!username || !password) {
    console.error('用法: node scripts/admin-sql.mjs <用户名> <密码>');
    console.error('示例: node scripts/admin-sql.mjs admin2 \'Str0ngPass123\'');
    process.exit(1);
}

if (password.length < 8 || !/[a-zA-Z]/.test(password) || !/\d/.test(password)) {
    console.error('密码至少 8 位且需同时含字母和数字(与后台改密的校验规则一致)');
    process.exit(1);
}

const hash = await hashPassword(password);
const id = crypto.randomUUID();

// 用单引号包裹并把内部单引号翻倍,避免用户名/哈希里的特殊字符破坏 SQL
const q = (s) => `'${String(s).replace(/'/g, "''")}'`;

// must_change_password 用 true 而不是 1:前者 PostgreSQL 与 SQLite 都接受
console.log(
    `INSERT INTO admins (id, username, password_hash, must_change_password) `
    + `VALUES (${q(id)}, ${q(username)}, ${q(hash)}, true);`,
);
