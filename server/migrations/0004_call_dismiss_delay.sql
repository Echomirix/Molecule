ALTER TABLE calls ADD COLUMN dismiss_delay_sec INTEGER NOT NULL DEFAULT 3
    CHECK (dismiss_delay_sec BETWEEN 0 AND 300);

UPDATE calls
SET status = 'queued',
    pending_expire_at = NULL,
    pushed_at = COALESCE(pushed_at, created_at)
WHERE status = 'pending';

UPDATE calls
SET status = 'queued',
    playback_id = NULL,
    playback_started_at = NULL,
    playback_heartbeat_at = NULL
WHERE status = 'playing'
  AND playback_heartbeat_at IS NULL
  AND playback_started_at IS NULL;
