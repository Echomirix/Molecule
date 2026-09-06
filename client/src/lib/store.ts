import { reactive, computed } from 'vue';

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
  store.teacher = info;
  // 记忆上次选择的教室,默认第一个
  if (!store.currentClassid && info.classrooms.length > 0) {
    store.currentClassid = info.classrooms[0].classid;
  }
  if (store.currentClassid) localStorage.setItem('current_classid', store.currentClassid);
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
