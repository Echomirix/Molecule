# 教室呼叫系统

教师远程呼叫学生到办公室的两端系统:

- **C 端(PWA 网页)**:教师手机/电脑发起呼叫,扫码绑定身份,四页导航(呼叫/队列/历史/设置)
- **S 端(Avalonia 桌面)**:教室多媒体电脑,课间/放学全屏置顶播报 + 语音合成
- **中心服务器(Node.js)**:WebSocket 中转 + REST API + PostgreSQL 权威队列 + 教师认证授权
- **电教后台(/admin)**:管理教师、教室、授权、绑定码、设备吊销、审计日志

完整设计见 [docs/方案.md](docs/方案.md)。

## 目录结构

```
server/          Node.js 服务器(ws + express + pg + TypeScript)
client/          C 端 Vue 3 + Vite PWA(待实现)
s-client/        S 端 .NET 8 + Avalonia(待实现)
docs/            方案与使用指南
```

## 服务器开发

```bash
cd server
cp .env.example .env        # 配置 DATABASE_URL 等
npm install --ignore-scripts
npm run migrate             # 应用 schema(需先建好 callsystem 数据库)
npm run build
npm start                   # 启动 http://0.0.0.0:3000
npm test                    # 单元测试
```

> 注:若本地无 PostgreSQL,先用 `psql -c "CREATE DATABASE callsystem"` 建库。

## 部署(Docker)

```bash
cp .env.example .env        # 填 DATABASE_URL / 密码
docker compose up -d --build
```

## 环境变量

| 变量 | 说明 | 默认 |
|---|---|---|
| `PORT` | 监听端口 | 3000 |
| `DATABASE_URL` | PostgreSQL 连接 URL | — |
| `ADMIN_INIT_USER` | 初始管理员用户名 | admin |
| `ADMIN_INIT_PASS` | 初始管理员密码(首次登录强制改密) | — |
| `TZ` | 时区 | Asia/Shanghai |

## 关键技术决策

- 中心服务器中转,教师可用手机流量访问(非仅局域网)
- 教师身份认证 + 电教后台授权(教师 ↔ 教室多对多),扫码绑定 teacher_token 永久有效
- 呼叫生命周期:`pending`(8s 反悔期)→ `queued` → `playing` → `played`/`cancelled`
- 队列权威在服务器,S 端只是播放器,断网/重启不丢队列
- S 端集成 ClassIsland 官方 IPC 获取上下课时间
