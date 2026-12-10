interface PendingFlag {
  value: boolean;
}

/** 请求结束前只允许执行一次，成功或失败后都可再次提交。 */
export async function runPending(pending: PendingFlag, action: () => Promise<unknown> | unknown): Promise<boolean> {
  if (pending.value) return false;
  pending.value = true;
  try {
    await action();
    return true;
  } finally {
    pending.value = false;
  }
}
