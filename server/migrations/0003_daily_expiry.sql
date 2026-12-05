-- SQLite 不支持修改 CHECK，重建 calls 并保留既有记录和播放租约。
CREATE TABLE calls_new (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    classid TEXT NOT NULL REFERENCES classrooms(classid) ON DELETE CASCADE,
    teacher_id TEXT,
    kind TEXT NOT NULL DEFAULT 'call' CHECK (kind IN ('call', 'notice')),
    student_name TEXT NOT NULL DEFAULT '',
    content TEXT NOT NULL DEFAULT '',
    reason TEXT NOT NULL DEFAULT '',
    location TEXT NOT NULL DEFAULT '办公室',
    teacher_name TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'pending'
        CHECK (status IN ('pending', 'queued', 'playing', 'played', 'cancelled', 'expired')),
    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    pending_expire_at TEXT,
    pushed_at TEXT,
    played_at TEXT,
    cancelled_at TEXT,
    playback_revision INTEGER NOT NULL DEFAULT 0,
    playback_id TEXT,
    playback_started_at TEXT,
    playback_heartbeat_at TEXT,
    expired_at TEXT
);
INSERT INTO calls_new (id, classid, teacher_id, kind, student_name, content, reason,
                       location, teacher_name, status, created_at, pending_expire_at,
                       pushed_at, played_at, cancelled_at, playback_revision, playback_id,
                       playback_started_at, playback_heartbeat_at)
SELECT id, classid, teacher_id, kind, student_name, content, reason,
       location, teacher_name, status, created_at, pending_expire_at,
       pushed_at, played_at, cancelled_at, playback_revision, playback_id,
       playback_started_at, playback_heartbeat_at FROM calls;
-- 旧表最高 id 可能已被历史清理删除，不能仅依靠存留行恢复 AUTOINCREMENT。
-- 不直接写 sqlite_sequence：用临时行让 SQLite 自己推进新表的序号，再删除临时行。
INSERT INTO classrooms (classid) VALUES ('__calls_sequence_migration__');
INSERT INTO calls_new (id, classid)
SELECT seq + 1, '__calls_sequence_migration__'
FROM sqlite_sequence WHERE name = 'calls';
DELETE FROM calls_new WHERE classid = '__calls_sequence_migration__';
DELETE FROM classrooms WHERE classid = '__calls_sequence_migration__';
DROP TABLE calls;
ALTER TABLE calls_new RENAME TO calls;
CREATE INDEX idx_calls_classid_status ON calls(classid, status);
CREATE INDEX idx_calls_teacher_id ON calls(teacher_id);
CREATE INDEX idx_calls_created_at ON calls(created_at);
