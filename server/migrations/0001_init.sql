-- 教室呼叫系统 schema(SQLite / Cloudflare D1)
--
-- 与 PostgreSQL 版(src/schema.sql)语义一致,差异全部来自方言:
--   uuid        → TEXT(应用层生成的 UUID 字符串)
--   serial      → INTEGER PRIMARY KEY AUTOINCREMENT
--   timestamptz → TEXT(ISO 8601;见下方"时间格式"说明)
--   boolean     → INTEGER(0/1)
--   jsonb       → TEXT
--   枚举类型     → TEXT + CHECK 约束
--
-- 时间格式(关键):SQLite 没有原生时间类型,比较即字符串比较,因此全库必须是同一种
-- 格式,否则大小关系会错乱 —— 例如 '2026-09-19 10:00'(空格)在字典序上小于
-- '2026-09-19T10:00'(T,0x54 > 0x20),即便两者是同一时刻。
-- 约定:一律用 strftime 的 '%Y-%m-%dT%H:%M:%fZ',产出 2026-09-19T10:54:52.843Z,
-- 与 JS 的 new Date().toISOString() 逐字符一致(见 db/d1.ts 的 toD1Value)。
--
-- 注意:service 层的 INSERT 大多不显式传 created_at(原先依赖 PostgreSQL 的
-- DEFAULT now()),所以这里的默认值是必需的,不能省略。

CREATE TABLE IF NOT EXISTS classrooms (
    classid      TEXT PRIMARY KEY,
    name         TEXT NOT NULL DEFAULT '',
    created_at   TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    last_seen_at TEXT
);

CREATE TABLE IF NOT EXISTS students (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    classid    TEXT NOT NULL REFERENCES classrooms(classid) ON DELETE CASCADE,
    name       TEXT NOT NULL,
    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    UNIQUE (classid, name)
);

CREATE TABLE IF NOT EXISTS presets (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    classid    TEXT NOT NULL REFERENCES classrooms(classid) ON DELETE CASCADE,
    kind       TEXT NOT NULL CHECK (kind IN ('reason', 'location')),
    value      TEXT NOT NULL,
    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS calls (
    id                INTEGER PRIMARY KEY AUTOINCREMENT,
    classid           TEXT NOT NULL REFERENCES classrooms(classid) ON DELETE CASCADE,
    teacher_id        TEXT,                                     -- 权限依据,教师被物理删除后置空,不设外键
    kind              TEXT NOT NULL DEFAULT 'call' CHECK (kind IN ('call', 'notice')),
    student_name      TEXT NOT NULL DEFAULT '',
    content           TEXT NOT NULL DEFAULT '',
    reason            TEXT NOT NULL DEFAULT '',
    location          TEXT NOT NULL DEFAULT '办公室',
    teacher_name      TEXT NOT NULL DEFAULT '',                 -- 冗余快照,教师改名/删除后不变
    status            TEXT NOT NULL DEFAULT 'pending'
        CHECK (status IN ('pending', 'queued', 'playing', 'played', 'cancelled')),
    created_at        TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    pending_expire_at TEXT,                                     -- 8 秒反悔期到期时间,重启恢复用
    pushed_at         TEXT,                                     -- 反悔期结束入队时间
    played_at         TEXT,
    cancelled_at      TEXT
);

-- teacher_id 不设外键,教师删除时应用层级联删除
CREATE TABLE IF NOT EXISTS teachers (
    id         TEXT PRIMARY KEY,
    name       TEXT NOT NULL,
    disabled   INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS teacher_tokens (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    teacher_id   TEXT NOT NULL,
    token        TEXT NOT NULL UNIQUE,
    device_info  TEXT,
    created_at   TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    last_used_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS bind_codes (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    teacher_id TEXT NOT NULL,
    token      TEXT NOT NULL UNIQUE,
    expires_at TEXT NOT NULL,
    used       INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS teacher_classroom (
    teacher_id   TEXT NOT NULL,
    classroom_id TEXT NOT NULL REFERENCES classrooms(classid) ON DELETE CASCADE,
    granted_by   TEXT,
    granted_at   TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    PRIMARY KEY (teacher_id, classroom_id)
);

CREATE TABLE IF NOT EXISTS admins (
    id                   TEXT PRIMARY KEY,
    username             TEXT NOT NULL UNIQUE,
    password_hash        TEXT NOT NULL,
    must_change_password INTEGER NOT NULL DEFAULT 0,
    created_at           TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE IF NOT EXISTS audit_logs (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    admin_id    TEXT,
    action      TEXT NOT NULL,
    target_type TEXT,
    target_id   TEXT,
    detail      TEXT,
    ip          TEXT,
    created_at  TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

-- 面向 教室播报端的指令队列(dismiss=确认下课 / on_class=确认上课)。
-- 常驻模式靠 WebSocket 推送;边缘模式没有推送通道,必须落库由 教室播报端拉取,
-- 拉取时标记 delivered_at 作为回执。
CREATE TABLE IF NOT EXISTS player_commands (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    classid      TEXT NOT NULL REFERENCES classrooms(classid) ON DELETE CASCADE,
    action       TEXT NOT NULL CHECK (action IN ('dismiss', 'on_class')),
    created_at   TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    delivered_at TEXT
);

-- ============ 索引 ============

CREATE INDEX IF NOT EXISTS idx_calls_classid_status ON calls(classid, status);
CREATE INDEX IF NOT EXISTS idx_calls_teacher_id ON calls(teacher_id);
CREATE INDEX IF NOT EXISTS idx_calls_created_at ON calls(created_at);
CREATE UNIQUE INDEX IF NOT EXISTS idx_teacher_tokens_token ON teacher_tokens(token);
CREATE UNIQUE INDEX IF NOT EXISTS idx_bind_codes_token ON bind_codes(token);
CREATE INDEX IF NOT EXISTS idx_teacher_classroom_classroom ON teacher_classroom(classroom_id);
CREATE INDEX IF NOT EXISTS idx_audit_logs_created_at ON audit_logs(created_at);
CREATE INDEX IF NOT EXISTS idx_students_classid ON students(classid);
CREATE INDEX IF NOT EXISTS idx_classrooms_last_seen ON classrooms(last_seen_at);
CREATE INDEX IF NOT EXISTS idx_player_commands_classid ON player_commands(classid, delivered_at);
