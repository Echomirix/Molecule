import {randomBytes, randomUUID} from 'node:crypto';
import bcrypt from 'bcryptjs';

/** 生成随机 token(教师会话/绑定码),hex 长度 64 */
export function randomToken(): string {
    return randomBytes(32).toString('hex');
}

export function newUuid(): string {
    return randomUUID();
}

export async function hashPassword(plain: string): Promise<string> {
    return bcrypt.hash(plain, 10);
}

export async function verifyPassword(plain: string, hash: string): Promise<boolean> {
    return bcrypt.compare(plain, hash);
}
