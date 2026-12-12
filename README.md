# Molecule 教室呼叫系统

[![构建](https://github.com/Echomirix/Molecule/actions/workflows/build.yml/badge.svg)](https://github.com/Echomirix/Molecule/actions/workflows/build.yml)
![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4)
![.NET](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white)
![Vue](https://img.shields.io/badge/Vue-3-4FC08D?logo=vuedotjs&logoColor=white)
![Cloudflare Workers](https://img.shields.io/badge/Cloudflare-Workers-F38020?logo=cloudflare&logoColor=white)

教师通过网页发起学生呼叫或通知，教室电脑根据课表与播放设置显示画面并播报语音。

| 模块 | 用途 | 代码位置 |
|---|---|---|
| `teacher` | 教师身份绑定、呼叫、队列、历史与设置 | `teacher/` |
| `admin` | 教师、教室、授权、设备、记录和日志管理 | `teacher/src/admin/` |
| `player` | 教室电脑的磁吸挂件、课表集成和语音播报 | `player/` |
| `server` | 认证、业务接口、数据存储与消息投递 | `server/` |

`teacher` 与 `admin` 共用 Vue 3/Vite 工程，访问入口分别是 `/` 和 `/admin`。`player` 使用 .NET 8/Avalonia。服务端使用 Hono，支持 Node.js/PostgreSQL 和 Cloudflare Workers/D1 两种部署。

管理后台每次登录有效期为 24 小时，关闭标签页或重启浏览器后仍可继续使用。主动退出会清除本机登录凭据。

## 界面预览

以下为 Windows 播报端的实际运行界面，使用演示数据。截图采用纯色背景隔离桌面，地址与教室编号均为示例。

<table>
  <tr>
    <th width="40%">桌面挂件</th>
    <th width="60%">播放设置</th>
  </tr>
  <tr>
    <td valign="top"><img src="docs/screenshots/player-widget.png" alt="播报端展开挂件，显示待播队列和确认下课按钮" width="360"></td>
    <td valign="top"><img src="docs/screenshots/player-settings.png" alt="播报端设置页，包含服务器连接、下课确认与课前停止设置" width="540"></td>
  </tr>
</table>

**学生呼叫**

![全屏呼叫界面：千早爱音同学，RiNG，事由为乐队练习，长崎爽世呼叫](docs/screenshots/player-call.png)

**文字通知**

![全屏通知界面：为什么要演奏春日影！？ Soyo 通知](docs/screenshots/player-notice.png)

## 使用流程

1. 启动服务端和教室播报端，播报端首次生成教室编号并在连接服务端时登记教室。
2. 管理员在管理后台设置教室名称、创建教师、分配教室并生成一次性绑定码。
3. 教师在绑定页粘贴绑定码，或选择「扫码绑定」扫描管理员生成的二维码。一次性绑定码有效期为 5 分钟，兑换后的教师登录状态不自动过期。
4. 教师选择教室、填写呼叫或通知，经二次确认后提交。记录立即进入待播队列。
5. 播报端按确认方式、课表、缓冲和课前停止设置处理队列。

已绑定教师可在设置中扫描播报端提供的教室二维码，确认后添加教室。教师身份绑定与添加教室的具体操作见[教师端使用指南](docs/教师端使用指南.md)。

## 播报端配置与播放

配置文件优先保存在 **EXE 所在目录的 `settings.json`**。该目录不可写时，回退到 `%AppData%\ClassCallDisplay\settings.json`。程序目录尚无配置时，会尝试复制旧 AppData 配置。实际使用路径显示在设置窗口中。

首次启动生成 `classid` 并保存。配置已有编号时继续沿用，升级时应保留配置文件。

| 项目 | 当前行为 |
|---|---|
| 下课确认 | 默认需要点击「确认下课」。关闭后由 ClassIsland 课间或放学状态触发 |
| 课表不可用 | 确认模式可手动播放，自动模式继续等待课表 |
| 下课缓冲 | 默认关闭。启用后默认 30 秒，可设置为 0–3600 秒，课表模式下生效 |
| 课前停止 | 默认 3 分钟，可设置为 0–120 分钟。每条开始前检查，放学阶段免除此限制 |
| 自动拉满音量 | 默认开启；正式播报时系统与本程序音量 100%、语音增益 500%，全部语音结束后恢复系统与本程序原音量及静音状态 |
| 手动播报音量 | 关闭自动拉满后可调 0–500%，默认 100%，由应用内采样增益控制 |
| 试听 | 设置和运行诊断共用「千早爱音同学，请到 RiNG」样音。播报端自动模式下使用 500% 增益，否则按当前输入值播放；不改变系统音量 |
| 收起全屏 | 双击画面收起，语音继续。系统允许时随后发送通知 |
| 自动收起 | 播完全部语音遍数与间隔后，再停留教师选择的 0–300 秒，默认 3 秒；无可用语音时保留至少 8 秒阅读时间后再停留 |
| 连接方式 | 常驻服务使用 WebSocket，边缘服务使用 HTTP 轮询，默认每 30 秒同步 |
| 跨天过期 | 北京时间次日零点后，前一天未播完的呼叫与通知转为“已过期”，不再补播 |

折叠挂件高约 60 DIP，点击整块区域即可展开，左右箭头表示展开和收起方向。展开、折叠有连续动画，展开高度按内容调整；关闭下课确认后不保留按钮占位。

教师端队列和管理后台教室卡片会显示播报端上报的等待原因、状态是否过期及最近在线时间。设备尚未完成首次状态上报时，页面会提示等待状态上报。

播报端开始播放前先向服务端确认本次播放，播放期间发送心跳。完成和中断回执写入配置文件旁的 `playback-outbox-*.json`，网络恢复后重试，服务端确认后移除。重播使用新的修订号，旧播放回执不能覆盖新一轮的状态。

设置窗口的「运行诊断」可查看连接和待上报回执，手动检查服务器、试听音频、发送测试通知，并导出脱敏诊断文件。

语音优先使用 Microsoft Edge 在线朗读接口，失败后尝试 Windows SAPI，再降级为系统提示音。网络、语音包和输出设备会影响实际播报结果。

操作细节见[教室播报端使用指南](docs/教室播报端使用指南.md)。

播放器随包提供 Noto Sans SC 简体中文黑体，统一界面及播报正文的字体。字体来源与许可见[字体说明](player/ThirdParty/noto-sans-sc/NOTICE.md)。设置页采用统一的右侧开关、分组卡片和固定保存区。

## 本地开发与验证

仓库声明 Node.js 22 及以上，CI 使用 Node.js 24。包含 SQLite 回归验证的完整检查建议使用 Node.js 24。桌面构建需要 .NET 8 兼容 SDK 与 Windows 目标依赖。

在根目录安装网页和服务端依赖。

```bash
npm run install:all
```

复制 `server/.env.example` 为 `server/.env`，配置 PostgreSQL 连接和管理员信息，然后启动开发环境。

```bash
npm run dev
```

开发脚本同时运行服务端和 Vite。Vite 默认使用 5173 端口，并将 `/api`、`/ws` 代理到本机 3000 端口。单独开发网页可运行 `npm --prefix teacher run dev`。

```bash
npm run build
npm test
npm run test:player
npm run verify
dotnet build player/Player.csproj
```

`npm run build` 构建网页和服务端。网页构建会清空并重建被 Git 忽略的 `server/public/`，输出教师端和管理后台两个入口。`npm run verify` 包含服务端编译、D1/SQLite 检查和 Worker 依赖检查。`npm run test:player` 运行无额外依赖的回执与状态机回归检查。

## 升级播放确认协议

协议包含播放修订号、尝试 ID、开始时间、心跳时间和播报端状态快照，以及跨天过期状态。播放回执必须携带本次播放标识与修订号，不再接受旧版 s-client 的无标识回执和 WebSocket 播放上报。先更新服务端并执行数据库迁移，再启动服务、更新网页和 Player。

PostgreSQL 在 `server/` 运行 `npm run build`、`npm run migrate`，补齐过期、播放租约和语音播完后停留时间等字段。D1 通过 `npm run migrate:d1` 依次应用全部未执行迁移，包括 `0004_call_dismiss_delay.sql` 和 `0005_d1_hot_path_indexes.sql`。迁移将旧的待入队记录转为待播，保留原创建时间，跨天过期规则继续生效。已有 PostgreSQL 数据库必须先迁移再重启；普通启动不会补齐字段。GitHub Workers 部署工作流会先应用 D1 迁移，再部署服务。

升级播报端时保留 `settings.json` 及同目录的回执文件。回执文件按服务地址和教室编号隔离。

跨天以北京时间（UTC+8）自然日为准，`queued`、`playing` 的昨日记录转为 `expired`，保留历史且拒绝迟到播放回执。Node 每 30 秒、Workers 每分钟清理，相关 API 请求及播放器重连也会检查。Player 在本地零点清队列并停播，断网时同样禁止次日补播。已播和已撤销状态保留，昨日记录不能重新入队，需要再次发送时创建新呼叫。

## 发布教室播报端

根目录的 `npm run build:player` 将原生依赖打入 EXE，固定发布到 `player/bin/latest/`，后续版本覆盖此目录。等价命令如下。

```bash
dotnet publish player/Player.csproj -c Release -r win-x64 --self-contained true -p:IncludeNativeLibrariesForSelfExtract=true -m:1 -o player/bin/latest
```

可执行文件名为 `ClassCallDisplay.exe`。普通发布目录可能同时包含原生 DLL，分发时应携带完整发布目录。复制新版到原安装位置时保留 `settings.json`。

本地只保留最新版发布目录；需要压缩交付时，将整个 `latest/` 重新压缩为 `player/bin/ClassCallDisplay-latest.zip` 并覆盖旧压缩包，避免目录与压缩包版本不一致。清理旧构建前，先单独保留其中的 `settings.json` 和 `playback-outbox-*.json`。

Edge 在线语音的 GEC v2 实现移植自 `rany2/edge-tts`，该部分按 LGPLv3 授权，来源与完整许可见 [第三方说明](player/ThirdParty/edge-tts/NOTICE.md)。发布目录保留 `ThirdParty/` 与 `source/player/`，分发时一并携带；后者包含可重编译的播放器源码，不含本机配置。进入 `source/player/` 后可使用相同的 `dotnet publish` 命令重编译。

## 部署 Node.js/PostgreSQL

在 `server/` 中复制环境变量模板，安装依赖并构建。网页也需要先构建到 `server/public/`。

```bash
npm run build
cd server
npm start
```

默认监听 3000 端口。`GET /api/health` 返回 `{"ok":true}`，可用于检查 HTTP 服务。数据库不存在时，自动建库需要数据库账号具备对应权限。

首次启动在 `admins` 表不存在时应用 PostgreSQL schema。已有数据库的结构升级需在 `server/` 运行以下命令。

```bash
npm run build
npm run migrate
```

`AUTO_MIGRATE=0` 关闭启动时自动建库与建表，手工迁移入口仍可使用。

## 部署 Cloudflare Workers/D1

配置位于 [server/wrangler.toml](server/wrangler.toml)。将 D1 数据库绑定设为自己的数据库，构建网页和服务端，然后在 `server/` 中执行。

```bash
npm run migrate:d1
npx wrangler secret put ADMIN_TOKEN_SECRET
npx wrangler secret put ADMIN_INIT_PASS
npm run deploy:worker
```

Worker 使用 D1 保存数据、ASSETS 托管网页、Cron 执行后台清理。播报端在设置里勾选边缘模式，填写 Worker 的 HTTP(S) 基地址。教师端每次刷新队列会同时获取教室状态。设备列表里的最近使用时间每五分钟最多写入一次，教师身份和授权仍会逐次验证。

边缘模式下，Player 随同步和待机保活请求上报状态，状态变化时另行通知。默认每 30 秒同步，稳定时约每分钟更新一次在线时间。同步间隔超过 35 秒时每轮保活都写入，在线判定窗口仍为 90 秒。跨天过期和播放租约每分钟检查，已结束的历史记录和已投递指令每天北京时间 00:05 清理一次。

部署时先应用 D1 迁移并更新 Worker，再更新 Player。可临时将 Worker 变量 `D1_LOG_METRICS` 设为 `1`，在日志中查看各条 SQL 的 `rows_read` 和 `rows_written`，默认关闭。按天汇总的实际用量可在 Cloudflare 控制台的 D1 数据库指标中查看。

GitHub 的 `build` 工作流在主分支推送时构建产物。`deploy-worker` 工作流由手动触发或 `v*` 标签触发，普通主分支推送只触发构建。

通过 GitHub 部署时，在仓库 Settings → Secrets and variables → Actions 中配置 `CLOUDFLARE_API_TOKEN`、`CLOUDFLARE_ACCOUNT_ID`、`CLOUDFLARE_D1_DATABASE_ID`、`ADMIN_INIT_USER`、`ADMIN_INIT_PASS` 和 `ADMIN_TOKEN_SECRET`。工作流在 CI 检出目录中临时写入 D1 数据库 ID 和初始管理员用户名，仓库内保留占位配置。缺失或无效的 D1 ID、用户名会在构建与迁移前被拦截。已有部署应沿用原数据库 ID；初始账号配置不会修改已经存在的管理员账号。

## Docker

复制根目录的 `.env.example` 为 `.env`，配置数据库密码和初始管理员信息。数据库连接中的密码应与 `POSTGRES_PASSWORD` 对应。

当前 `docker-compose.yml` 启动 app 与 PostgreSQL 16，并使用 volume 持久化数据库。正式部署还需向 app 容器注入 `ADMIN_TOKEN_SECRET`。当前 Compose 的 `app.environment` 没有这一项，在配置中加入以下映射，并在根目录 `.env` 中设置值。

```yaml
services:
  app:
    environment:
      ADMIN_TOKEN_SECRET: ${ADMIN_TOKEN_SECRET}
```

```bash
docker compose up -d --build
```

## 配置项

| 配置项 | 用途 |
|---|---|
| `IP`、`PORT` | Node.js 监听地址和端口，默认 `0.0.0.0:3000` |
| `DATABASE_URL` | Node.js 模式的 PostgreSQL 连接字符串 |
| `ADMIN_INIT_USER`、`ADMIN_INIT_PASS` | 管理员表为空时创建的初始账号，已有账号不受该值更新影响 |
| `ADMIN_TOKEN_SECRET` | 管理员会话签名密钥，生产环境必须配置 |
| `AUTO_MIGRATE` | Node.js 启动时的自动建库、建表开关，默认启用 |
| `RUNTIME` | `server` 或 `serverless`，Workers 配置为后者 |
| `DEV`、`CLIENT_DEV_URL` | 开发导航与 Vite 地址，通常由开发脚本处理 |
| `TZ` | 运行环境时区，Compose 当前配置为 `Asia/Shanghai` |

管理员密码使用 PBKDF2-HMAC-SHA256 哈希，会话使用有效期 24 小时的 HMAC 令牌。教师设备令牌保存在浏览器 localStorage，不设置自动到期时间；关闭浏览器后可恢复身份，断网或服务器临时故障不会清除令牌。主动退出、管理员吊销或停用账号后需要重新绑定，清除浏览器网站数据也会移除本机令牌。

## 进一步阅读

- [教师认证与授权](docs/教师认证机制设计.md)
- [教师端使用指南](docs/教师端使用指南.md)
- [教室播报端使用指南](docs/教室播报端使用指南.md)
