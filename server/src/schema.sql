-- 教室呼叫系统数据库 schema(PostgreSQL)
-- 幂等:可重复执行

CREATE
EXTENSION IF NOT EXISTS pgcrypto;

-- ============ 核心业务表 ============

CREATE TABLE IF NOT EXISTS classrooms
(
    classid
    uuid
    PRIMARY
    KEY
    DEFAULT
    gen_random_uuid
(
),
    name text NOT NULL DEFAULT '',
    created_at timestamptz NOT NULL DEFAULT now
(
)
    );

CREATE TABLE IF NOT EXISTS students
(
    id
    serial
    PRIMARY
    KEY,
    classid
    uuid
    NOT
    NULL
    REFERENCES
    classrooms
(
    classid
) ON DELETE CASCADE,
    name text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now
(
),
    UNIQUE
(
    classid,
    name
)
    );

CREATE TABLE IF NOT EXISTS presets
(
    id
    serial
    PRIMARY
    KEY,
    classid
    uuid
    NOT
    NULL
    REFERENCES
    classrooms
(
    classid
) ON DELETE CASCADE,
    kind text NOT NULL CHECK
(
    kind
    IN
(
    'reason',
    'location'
)),
    value text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now
(
)
    );

-- 呼叫状态枚举(幂等创建)
DO
$$
BEGIN
CREATE TYPE call_status AS ENUM ('pending', 'queued', 'playing', 'played', 'cancelled');
EXCEPTION WHEN duplicate_object THEN null;
END $$;

-- 已有数据库需通过 npm run migrate 添加枚举值；启动时若表已存在会跳过 DDL。
ALTER TYPE call_status ADD VALUE IF NOT EXISTS 'expired';

CREATE TABLE IF NOT EXISTS calls
(
    id
    bigserial
    PRIMARY
    KEY,
    classid
    uuid
    NOT
    NULL
    REFERENCES
    classrooms
(
    classid
) ON DELETE CASCADE,
    teacher_id uuid, -- 权限依据,教师被物理删除后置空,不设外键
    kind text NOT NULL DEFAULT 'call', -- call=呼叫学生,notice=发送通知
    student_name text NOT NULL DEFAULT '', -- 通知时为空
    content text NOT NULL DEFAULT '', -- 通知正文(呼叫时为空)
    reason text NOT NULL DEFAULT '',
    location text NOT NULL DEFAULT '办公室',
    teacher_name text NOT NULL DEFAULT '', -- 冗余快照,教师改名/删除后不变
    dismiss_delay_sec integer NOT NULL DEFAULT 3 CHECK (dismiss_delay_sec BETWEEN 0 AND 300),
    status call_status NOT NULL DEFAULT 'queued',
    created_at timestamptz NOT NULL DEFAULT now
(
),
    pending_expire_at timestamptz, -- 旧版待处理记录字段,迁移后不再使用
    pushed_at timestamptz, -- 入队时间
    played_at timestamptz,
    cancelled_at timestamptz
    );

-- 兼容已存在的库:补充"通知"相关字段(幂等)
ALTER TABLE calls
    ADD COLUMN IF NOT EXISTS kind text NOT NULL DEFAULT 'call';
ALTER TABLE calls
    ADD COLUMN IF NOT EXISTS content text NOT NULL DEFAULT '';
ALTER TABLE calls ADD COLUMN IF NOT EXISTS playback_revision integer NOT NULL DEFAULT 0;
ALTER TABLE calls ADD COLUMN IF NOT EXISTS playback_id text;
ALTER TABLE calls ADD COLUMN IF NOT EXISTS playback_started_at timestamptz;
ALTER TABLE calls ADD COLUMN IF NOT EXISTS playback_heartbeat_at timestamptz;
ALTER TABLE calls ADD COLUMN IF NOT EXISTS expired_at timestamptz;
ALTER TABLE calls ADD COLUMN IF NOT EXISTS dismiss_delay_sec integer NOT NULL DEFAULT 3;
UPDATE calls SET status = 'queued', pending_expire_at = NULL, pushed_at = COALESCE(pushed_at, created_at)
WHERE status = 'pending';
UPDATE calls SET status = 'queued', playback_id = NULL,
    playback_started_at = NULL, playback_heartbeat_at = NULL
WHERE status = 'playing' AND playback_heartbeat_at IS NULL AND playback_started_at IS NULL;
DO $$ BEGIN
    ALTER TABLE calls ADD CONSTRAINT calls_dismiss_delay_sec_check
        CHECK (dismiss_delay_sec BETWEEN 0 AND 300);
EXCEPTION WHEN duplicate_object THEN NULL;
END $$;
ALTER TABLE calls
    ALTER COLUMN student_name SET DEFAULT '';
ALTER TABLE calls
    ALTER COLUMN status SET DEFAULT 'queued';
DO
$$
BEGIN
ALTER TABLE calls
    ADD CONSTRAINT calls_kind_check CHECK (kind IN ('call', 'notice'));
EXCEPTION WHEN duplicate_object THEN null;
END $$;

-- ============ 认证与授权表 ============

CREATE TABLE IF NOT EXISTS teachers
(
    id
    uuid
    PRIMARY
    KEY
    DEFAULT
    gen_random_uuid
(
),
    name text NOT NULL,
    disabled boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now
(
)
    );

-- teacher_id 不设外键,教师删除时应用层级联删除
CREATE TABLE IF NOT EXISTS teacher_tokens
(
    id
    serial
    PRIMARY
    KEY,
    teacher_id
    uuid
    NOT
    NULL,
    token
    text
    NOT
    NULL
    UNIQUE,
    device_info
    text,
    created_at
    timestamptz
    NOT
    NULL
    DEFAULT
    now
(
),
    last_used_at timestamptz NOT NULL DEFAULT now
(
)
    );

CREATE TABLE IF NOT EXISTS bind_codes
(
    id
    serial
    PRIMARY
    KEY,
    teacher_id
    uuid
    NOT
    NULL,
    token
    text
    NOT
    NULL
    UNIQUE,
    expires_at
    timestamptz
    NOT
    NULL,
    used
    boolean
    NOT
    NULL
    DEFAULT
    false,
    created_at
    timestamptz
    NOT
    NULL
    DEFAULT
    now
(
)
    );

CREATE TABLE IF NOT EXISTS teacher_classroom
(
    teacher_id
    uuid
    NOT
    NULL,
    classroom_id
    uuid
    NOT
    NULL
    REFERENCES
    classrooms
(
    classid
) ON DELETE CASCADE,
    granted_by uuid,
    granted_at timestamptz NOT NULL DEFAULT now
(
),
    PRIMARY KEY
(
    teacher_id,
    classroom_id
)
    );

CREATE TABLE IF NOT EXISTS admins
(
    id
    uuid
    PRIMARY
    KEY
    DEFAULT
    gen_random_uuid
(
),
    username text NOT NULL UNIQUE,
    password_hash text NOT NULL,
    must_change_password boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now
(
)
    );

-- ============ 审计日志表 ============

CREATE TABLE IF NOT EXISTS audit_logs
(
    id
    bigserial
    PRIMARY
    KEY,
    admin_id
    uuid,
    action
    text
    NOT
    NULL,
    target_type
    text,
    target_id
    text,
    detail
    jsonb,
    ip
    text,
    created_at
    timestamptz
    NOT
    NULL
    DEFAULT
    now
(
)
    );

-- ============ 教室播报端在线与指令(轮询通道) ============

-- 教室播报端最后活跃时间:WebSocket 心跳与轮询拉取都会刷新它。
-- 在线判定由此替代原先进程内存里的连接注册表(wsHub.isSOnline)——
-- 轮询模式下没有连接,"最近一次拉取"是 教室播报端存在与否的唯一依据;
-- 换成持久化时间戳后两种模式共用一套判定,也不再受单进程内存限制。
ALTER TABLE classrooms
    ADD COLUMN IF NOT EXISTS last_seen_at timestamptz;
ALTER TABLE classrooms ADD COLUMN IF NOT EXISTS player_status text;
ALTER TABLE classrooms ADD COLUMN IF NOT EXISTS player_status_at timestamptz;

-- 面向 教室播报端的指令队列(dismiss=确认下课 / on_class=确认上课)。
-- 原实现只有"写接口 → WebSocket 推送"一步;轮询模式没有推送通道,
-- 必须落库由 教室播报端拉取,拉取时标记 delivered_at 作为回执。
CREATE TABLE IF NOT EXISTS player_commands
(
    id bigserial PRIMARY KEY,
    classid uuid NOT NULL REFERENCES classrooms(classid) ON DELETE CASCADE,
    action text NOT NULL CHECK (action IN ('dismiss', 'on_class')),
    created_at timestamptz NOT NULL DEFAULT now(),
    delivered_at timestamptz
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
