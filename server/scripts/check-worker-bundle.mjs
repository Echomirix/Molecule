/**
 * Worker 打包依赖体检。
 *
 * Workers 里没有 Node 内置模块,也没有 ws / pg 这些包 —— 只要 dist/worker.js 的
 * import 图里出现一个,部署时就会失败(而本地 tsc 完全看不出问题,因为 Node 侧能用)。
 *
 * 这个脚本从 dist/worker.js 出发递归追踪相对导入,把命中的 Node 专有依赖列出来。
 * 它是"边缘化"这轮重构的验收线:业务层曾静态 import wsHub(依赖 ws 包),
 * 就是被这类检查发现并逼出广播层抽象的。
 *
 * 用法(需先 npm run build):
 *   node scripts/check-worker-bundle.mjs
 */
import {existsSync, readFileSync} from 'node:fs';
import {dirname, relative, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';

// 以脚本自身位置定位,而不是 process.cwd() —— 这样从仓库根目录执行也能工作
const serverRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');

/** Node 内置模块与已知的 Node 专有包 */
const NODE_ONLY = /^(node:|ws$|pg$|express$|dotenv$|bcryptjs$)/;

const seen = new Set();
const problems = [];

function visit(file) {
    if (seen.has(file)) return;
    seen.add(file);
    if (!existsSync(file)) return;

    const src = readFileSync(file, 'utf8');
    const short = relative(serverRoot, file); // 相对 server/ 显示,便于定位

    // 同时匹配 `import x from '...'` 与副作用导入 `import '...'`
    const specs = [
        ...src.matchAll(/(?:import|export)[^'"]*?from\s+['"]([^'"]+)['"]/g),
        ...src.matchAll(/\bimport\s+['"]([^'"]+)['"]/g),
    ].map((m) => m[1]);

    for (const spec of specs) {
        if (NODE_ONLY.test(spec)) {
            problems.push(`${short} → ${spec}`);
            continue;
        }
        if (spec.startsWith('.')) visit(resolve(dirname(file), spec));
    }
}

const entry = resolve(serverRoot, 'dist', 'worker.js');
if (!existsSync(entry)) {
    console.error('未找到 dist/worker.js,请先运行 npm run build(或根目录的 npm run build:server)');
    process.exit(1);
}

visit(entry);

console.log(`追踪 ${seen.size} 个模块(从 dist/worker.js 出发)`);
if (problems.length === 0) {
    console.log('OK:import 图里没有任何 Node 专有依赖,可在 Workers 上运行');
    process.exit(0);
}

console.log(`发现 ${problems.length} 处 Node 专有依赖 —— 这些会让 Workers 部署失败:`);
for (const p of problems) console.log('  - ' + p);
process.exit(1);
