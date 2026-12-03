/**
 * 教师端的本地偏好设置。
 *
 * 教师端是纯浏览器 PWA(构建产物就是静态文件),没有可编辑的服务端配置文件 ——
 * 所以这类"每台设备自己说了算"的参数存在 localStorage,并在设置页里暴露出来。
 * 与账号无关,换浏览器/清缓存会回到默认值。
 */

const QUEUE_POLL_KEY = 'queue_poll_ms';

/** 队列兜底轮询的默认间隔(毫秒)。WS 正常时它只是兜底,不必太快。 */
export const DEFAULT_QUEUE_POLL_MS = 5000;

/** 允许范围:1-120 秒 */
export const MIN_QUEUE_POLL_MS = 1000;
export const MAX_QUEUE_POLL_MS = 120_000;

/** 读取队列轮询间隔(毫秒);未设置或非法时返回默认值 */
export function getQueuePollMs(): number {
  const raw = Number(localStorage.getItem(QUEUE_POLL_KEY));
  if (!Number.isFinite(raw) || raw <= 0) return DEFAULT_QUEUE_POLL_MS;
  return Math.min(MAX_QUEUE_POLL_MS, Math.max(MIN_QUEUE_POLL_MS, raw));
}

/** 保存队列轮询间隔(秒),返回钳制后的毫秒值 */
export function setQueuePollSeconds(seconds: number): number {
  const ms = Math.min(MAX_QUEUE_POLL_MS, Math.max(MIN_QUEUE_POLL_MS, Math.round(seconds * 1000)));
  localStorage.setItem(QUEUE_POLL_KEY, String(ms));
  return ms;
}

/** 读取队列轮询间隔(秒,供设置界面显示) */
export function getQueuePollSeconds(): number {
  return Math.round(getQueuePollMs() / 1000);
}
