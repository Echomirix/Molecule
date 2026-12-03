// 开发编排:一条命令同时拉起服务器(tsx watch)与前端 Vite dev server。
// 服务器以 DEV=1 运行(见 src/config.ts),此时不再托管 public/ 里的构建产物,
// 而是把页面请求跳转到 Vite,保证开发时看到的始终是实时前端。
import {spawn} from 'node:child_process';
import {dirname, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';

const serverDir = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const teacherDir = resolve(serverDir, '..', 'teacher');

const npm = process.platform === 'win32' ? 'npm.cmd' : 'npm';
const useShell = process.platform === 'win32';
// 与 config.clientDevUrl 的默认值保持一致;改端口时同步设置 CLIENT_PORT / CLIENT_DEV_URL
const clientPort = process.env.CLIENT_PORT ?? '5173';

const children = [];

function start(name, args, cwd, extraEnv = {}) {
    const child = spawn(npm, args, {
        cwd,
        shell: useShell,
        env: {...process.env, ...extraEnv},
        stdio: ['ignore', 'pipe', 'pipe'],
    });
    children.push(child);

    const prefix = `[${name}] `;
    const pipe = (stream, out) => {
        let rest = '';
        stream.setEncoding('utf8');
        stream.on('data', (chunk) => {
            rest += chunk;
            const lines = rest.split(/\r?\n/);
            rest = lines.pop() ?? '';
            for (const line of lines) out.write(prefix + line + '\n');
        });
        stream.on('end', () => {
            if (rest) out.write(prefix + rest + '\n');
        });
    };
    pipe(child.stdout, process.stdout);
    pipe(child.stderr, process.stderr);

    child.on('exit', (code, signal) => {
        console.log(`${prefix}进程已退出(code=${code ?? 'null'}, signal=${signal ?? 'null'})`);
        shutdown();
    });
}

let stopping = false;

function shutdown(code = 0) {
    if (stopping) return;
    stopping = true;
    for (const child of children) {
        if (child.exitCode === null && !child.killed) {
            if (process.platform === 'win32') {
                // Windows 下 npm 会派生子进程,必须整棵进程树结束
                spawn('taskkill', ['/pid', String(child.pid), '/T', '/F'], {stdio: 'ignore'});
            } else {
                child.kill('SIGTERM');
            }
        }
    }
    setTimeout(() => process.exit(code), 300).unref();
}

process.on('SIGINT', () => shutdown(0));
process.on('SIGTERM', () => shutdown(0));

console.log('[dev] 正在启动服务器(tsx watch)与前端(Vite dev server)...');
start('server', ['run', 'dev:server'], serverDir, {DEV: '1'});
start('teacher', ['run', 'dev', '--', '--port', clientPort, '--strictPort'], teacherDir);
