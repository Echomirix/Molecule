ALTER TABLE calls ADD COLUMN playback_revision INTEGER NOT NULL DEFAULT 0;
ALTER TABLE calls ADD COLUMN playback_id TEXT;
ALTER TABLE calls ADD COLUMN playback_started_at TEXT;
ALTER TABLE calls ADD COLUMN playback_heartbeat_at TEXT;
ALTER TABLE classrooms ADD COLUMN player_status TEXT;
ALTER TABLE classrooms ADD COLUMN player_status_at TEXT;
