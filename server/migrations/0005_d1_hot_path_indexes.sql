-- 过期清理只扫描未完成记录，避免每次触发遍历历史呼叫。
CREATE INDEX IF NOT EXISTS idx_calls_active_created
    ON calls(created_at)
    WHERE status IN ('queued', 'playing');

-- 播放租约每分钟回收。索引创建时间，不随心跳更新，避免心跳反复写索引。
CREATE INDEX IF NOT EXISTS idx_calls_playing_created
    ON calls(created_at)
    WHERE status = 'playing';

-- 轮询按教室及终态时间查询增量撤销和过期记录。
CREATE INDEX IF NOT EXISTS idx_calls_recent_terminal
    ON calls(classid, COALESCE(cancelled_at, expired_at) DESC)
    WHERE status IN ('cancelled', 'expired');

-- last_seen_at 每次播放器心跳都会写入。单教室查询使用主键，列表按固定数量读取，
-- 保留此索引会让每次心跳额外改写一个索引项。
DROP INDEX IF EXISTS idx_classrooms_last_seen;
