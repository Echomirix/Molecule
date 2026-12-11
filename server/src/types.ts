// 请求上下文中注入的身份(经中间件填充)
export interface TeacherAuth {
    teacherId: string;
    teacherName: string;
}

export interface AdminAuth {
    adminId: string;
    username: string;
}

// 扩展 Express Request,见 middleware 的声明合并
declare global {
    namespace Express {
        interface Request {
            teacher?: TeacherAuth;
            admin?: AdminAuth;
        }
    }
}

export type CallStatus = 'queued' | 'playing' | 'played' | 'cancelled' | 'expired';

/** call=呼叫学生,notice=发送通知 */
export type CallKind = 'call' | 'notice';

export interface CallRow {
    id: string;
    classid: string;
    teacher_id: string | null;
    kind: CallKind;
    student_name: string;
    content: string;
    reason: string;
    location: string;
    teacher_name: string;
    dismiss_delay_sec: number;
    status: CallStatus;
    playback_revision: number;
    playback_id: string | null;
    playback_started_at: string | null;
    playback_heartbeat_at: string | null;
    created_at: string;
    pushed_at: string | null;
    played_at: string | null;
    cancelled_at: string | null;
    expired_at: string | null;
}

export interface ClassroomRow {
    classid: string;
    name: string;
    created_at: string;
}
