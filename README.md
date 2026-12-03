# 教室呼叫系统

教师远程呼叫学生到办公室的系统:

- **教师端(PWA 网页)**:教师手机/电脑发起呼叫,扫码绑定身份,四页导航(呼叫/队列/历史/设置)
- **教室播报端(Avalonia 桌面)**:教室多媒体电脑,课间/放学全屏置顶播报 + 语音合成
- **中心服务器(Node.js)**:WebSocket 中转 + REST API + PostgreSQL 权威队列 + 教师认证授权
- **管理后台(/admin)**:管理教师、教室、授权、绑定码、设备吊销、审计日志

模块名称统一为 `teacher`（教师端）、`player`（教室播报端）、`admin`（管理后台）、`server`（服务端）。`admin` 与 `teacher` 共用网页工程，代码位于 `teacher/src/admin/`。

完整设计见 [docs/方案.md](docs/方案.md)。

## 目录结构

```
server/          Node.js 服务器(ws + express + pg + TypeScript)
teacher/         教师端 + 管理后台(Vue 3 + Vite,同一项目两个入口)
player/          教室播报端(.NET 8 + Avalonia)
docs/            方案与使用指南
```

## 根目录构建

```bash
npm run build:teacher     # teacher/ 教师端和管理后台
npm run build:player      # player/ 教室播报端
npm run build:server      # server/ 服务器
```

## 服务器开发

```bash
cd server
cp .env.example .env        # 配置 DATABASE_URL 等
npm install --ignore-scripts
npm run build
npm start                   # 启动 http://0.0.0.0:3000(首次启动自动建库 + 建表;托管 public/ 构建产物)
npm test                    # 单元测试
npm run dev                 # 开发:并行拉起服务器热重载 + 前端 Vite dev server
```

> 注:若本地无 PostgreSQL,先用 `psql -c "CREATE DATABASE molecule"` 建库。

## 前端开发(教师端 + 管理后台)

```bash
cd teacher
npm install --ignore-scripts
npm run build               # 产物输出到 server/public
# 仅调试前端:npm run dev(代理 /api 与 /ws 到 127.0.0.1:3000)
# 整套开发请在 server/ 下执行 npm run dev,会自动拉起本 dev server
```

前端有两个入口(同一 Vite 项目):

- `index.html` → 教师端 PWA(`/`)
- `admin.html` → 管理后台(`/admin`)

## 教室播报端(教室播放器)构建

```bash
cd player
dotnet build                       # 调试构建
dotnet publish -c Release -r win-x64 --self-contained true -p:IncludeNativeLibrariesForSelfExtract=true
# EXE 在 bin/Release/net8.0-windows10.0.19041.0/win-x64/publish/
```

教室播报端依赖:

- **ClassIsland** 运行中(通过官方 IPC 命名管道获取课表状态,未运行时每 5 秒轮询重连)
- Windows 自带中文语音包(edge-tts 失败时 SAPI 降级)
- 首次启动自动生成 `classid`,存 `%AppData%/ClassCallDisplay/settings.json`

教室播报端设置默认要求点击「确认下课」。关闭后，ClassIsland 的课间或放学状态会自动触发播放。课表模式下，两种触发方式均支持配置下课缓冲（默认关闭，时长默认 30 秒）和课前停止播报的时间（默认 3 分钟）。播报音量支持 0–500%，默认 100%，可在设置里离线试听当前输入值。双击播报画面可收起全屏，系统通知可用时会随后发送。

## 部署(Docker)

```bash
cp .env.example .env        # 填 DATABASE_URL / 密码
docker compose up -d --build
```

`Dockerfile` 为多阶段构建:先构建前端(teacher→static),再构建服务器,最终镜像同时托管 API 与静态页面。

## 环境变量

| 变量 | 说明 | 默认 |
|---|---|---|
| `PORT` | 监听端口 | 3000 |
| `DATABASE_URL` | PostgreSQL 连接 URL | — |
| `ADMIN_INIT_USER` | 初始管理员用户名 | admin |
| `ADMIN_INIT_PASS` | 初始管理员密码(首次登录强制改密) | — |
| `TZ` | 时区 | Asia/Shanghai |
| `POSTGRES_PASSWORD` | docker-compose 内 postgres 密码 | postgres |

## 上线流程(单教室)

1. 服务器:`docker compose up -d --build`,确认 `/api/health` 返回 ok
2. Cloudflare 灵活代理:域名指向服务器,浏览器侧 HTTPS,源站 HTTP
3. 教室电脑:安装 教室播报端 + ClassIsland,启动 教室播报端记下 classid
4. 管理后台 `/admin` 登录(初始账号密码)→ 登记教室名称 → 创建教师 → 授权教室 → 生成绑定码
5. 教师手机打开 教师端 → 输入/扫描绑定码 → 添加主屏幕 → 开始呼叫

## 关键技术决策

- 中心服务器中转,教师可用手机流量访问(非仅局域网)
- 教师身份认证 + 管理后台授权(教师 ↔ 教室多对多),扫码绑定 teacher_token 永久有效
- 呼叫生命周期：提交后直接进入 `queued` → `playing` → `played`/`cancelled`；旧版 `pending` 记录由服务器恢复入队
- 队列权威在服务器,教室播报端只是播放器,断网/重启不丢队列
- 教室播报端集成 ClassIsland 官方 IPC 获取上下课时间
- 播放状态机：上课静默排队，下课按设置确认与缓冲，课间逐条播报，放学自动播完
- 语音降级链:edge-tts → Windows SAPI → 提示音
