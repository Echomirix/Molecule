export interface PlayerStatusSnapshot {
  phase: string;
  reason: string;
  queue_count: number;
  buffer_seconds: number;
  classisland_connected: boolean;
}

export interface ClassroomPlaybackStatus {
  online: boolean;
  last_seen_at?: string | null;
  player_status_at?: string | null;
  player_status?: PlayerStatusSnapshot | null;
}

const reasons: Record<string, string> = {
  on_class: '上课中，呼叫静默排队',
  waiting_confirmation: '等待老师确认下课',
  waiting_schedule: '等待 ClassIsland 课表',
  buffering: '下课缓冲中',
  near_class: '临近上课，暂停新的播报',
  playing: '正在播报',
  idle: '等待新的呼叫',
  offline: '播报端连接中断',
};

export function playbackStatusText(status: ClassroomPlaybackStatus, now = Date.now()): string {
  if (!status.online) return '播报端离线，等待恢复连接';
  const timestamp = Date.parse(status.player_status_at ?? '');
  if (!status.player_status || !Number.isFinite(timestamp)) return '等待播报端上报播放状态';
  if (now - timestamp > 90_000) return '播放状态已过期，等待重新上报';

  const snapshot = status.player_status;
  if (snapshot.reason === 'buffering') {
    return `下课缓冲中，约 ${Math.max(0, Math.ceil(snapshot.buffer_seconds))} 秒`;
  }
  return reasons[snapshot.reason] ?? '播报端已连接';
}

export function lastSeenText(timestamp?: string | null): string {
  if (!timestamp || !Number.isFinite(Date.parse(timestamp))) return '尚未收到在线记录';
  return `最近在线 ${new Date(timestamp).toLocaleString('zh-CN')}`;
}
