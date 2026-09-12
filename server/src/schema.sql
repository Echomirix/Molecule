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
    status call_status NOT NULL DEFAULT 'pending',
    created_at timestamptz NOT NULL DEFAULT now
(
),
    pending_expire_at timestamptz, -- 8 秒反悔期到期时间,重启恢复用
    pushed_at timestamptz, -- 反悔期结束入队时间
    played_at timestamptz,
    cancelled_at timestamptz
    );

-- 兼容已存在的库:补充"通知"相关字段(幂等)
ALTER TABLE calls
    ADD COLUMN IF NOT EXISTS kind text NOT NULL DEFAULT 'call';
ALTER TABLE calls
    ADD COLUMN IF NOT EXISTS content text NOT NULL DEFAULT '';
ALTER TABLE calls
    ALTER COLUMN student_name SET DEFAULT '';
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

-- ============ 索引 ============

CREATE INDEX IF NOT EXISTS idx_calls_classid_status ON calls(classid, status);
CREATE INDEX IF NOT EXISTS idx_calls_teacher_id ON calls(teacher_id);
CREATE INDEX IF NOT EXISTS idx_calls_created_at ON calls(created_at);
CREATE UNIQUE INDEX IF NOT EXISTS idx_teacher_tokens_token ON teacher_tokens(token);
CREATE UNIQUE INDEX IF NOT EXISTS idx_bind_codes_token ON bind_codes(token);
CREATE INDEX IF NOT EXISTS idx_teacher_classroom_classroom ON teacher_classroom(classroom_id);
CREATE INDEX IF NOT EXISTS idx_audit_logs_created_at ON audit_logs(created_at);
CREATE INDEX IF NOT EXISTS idx_students_classid ON students(classid);
