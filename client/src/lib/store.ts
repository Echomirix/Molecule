import {computed, reactive} from 'vue';

export interface ClassroomInfo {
    classid: string;
    name: string;
    online: boolean;
}

export interface TeacherInfo {
    teacher_id: string;
    teacher_name: string;
    classrooms: ClassroomInfo[];
}

export const store = reactive({
    token: localStorage.getItem('teacher_token') || '',
    teacher: null as TeacherInfo | null,
    currentClassid: localStorage.getItem('current_classid') || '',
});

export const isBound = computed(() => !!store.token);

export function setTeacherToken(token: string): void {
    store.token = token;
    localStorage.setItem('teacher_token', token);
}

export function setTeacher(info: TeacherInfo): void {
    // classrooms 缺失时兜底为空数组(避免下游 .length/.map 抛错导致绑定流程中断)
    const classrooms = info.classrooms ?? [];
    store.teacher = {...info, classrooms};
    // 记忆上次选择的教室;若已记录的教室不在授权列表(换号/取消授权),回退到第一个
    const ids = classrooms.map((c) => c.classid);
    if (!store.currentClassid || !ids.includes(store.currentClassid)) {
        store.currentClassid = ids[0] ?? '';
    }
    if (store.currentClassid) localStorage.setItem('current_classid', store.currentClassid);
    else localStorage.removeItem('current_classid');
}

export function setCurrentClassid(classid: string): void {
    store.currentClassid = classid;
    localStorage.setItem('current_classid', classid);
}

export function clearAuth(): void {
    store.token = '';
    store.teacher = null;
    localStorage.removeItem('teacher_token');
}

export const currentClassroom = computed<ClassroomInfo | null>(() => {
    if (!store.teacher) return null;
    return store.teacher.classrooms.find((c) => c.classid === store.currentClassid) ?? store.teacher.classrooms[0] ?? null;
});
