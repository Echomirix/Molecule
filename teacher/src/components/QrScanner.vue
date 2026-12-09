<script lang="ts" setup>
import jsQR from 'jsqr';
import {onBeforeUnmount, onMounted, ref} from 'vue';

/**
 * 全屏扫码层:调后置摄像头取帧,交给 jsQR 解析。
 *
 * 生命周期上有一处必须小心 —— 摄像头是独占资源,任何退出路径(识别成功、点关闭、
 * 组件被销毁、启动失败)都必须走到 stop(),否则设备指示灯会一直亮着。
 */
const emit = defineEmits<{ detected: [text: string]; close: [] }>();
withDefaults(defineProps<{tip?: string}>(), {tip: '将教室端设置页的二维码放入框内'});

const videoEl = ref<HTMLVideoElement | null>(null);
const canvasEl = ref<HTMLCanvasElement | null>(null);
const error = ref('');
const starting = ref(true);

let stream: MediaStream | null = null;
let raf = 0;
let stopped = false;

/** 释放摄像头与取帧循环;可重复调用 */
function stop(): void {
    stopped = true;
    if (raf) cancelAnimationFrame(raf);
    raf = 0;
    stream?.getTracks().forEach((t) => t.stop());
    stream = null;
    if (videoEl.value) videoEl.value.srcObject = null;
}

function close(): void {
    stop();
    emit('close');
}

async function start(): Promise<void> {
    try {
        if (!navigator.mediaDevices?.getUserMedia) {
            starting.value = false;
            error.value = '扫码需要 HTTPS 或 localhost，请使用安全地址打开页面，或改用输入绑定码。';
            stop();
            return;
        }
        // facingMode 用 ideal 而非 exact:只有前置摄像头的设备(笔记本)也能退而求其次,
        // 用 exact 会直接抛错,连扫都扫不了。
        stream = await navigator.mediaDevices.getUserMedia({
            video: {facingMode: {ideal: 'environment'}, width: {ideal: 1280}, height: {ideal: 720}},
            audio: false,
        });
        if (stopped) {
            stream.getTracks().forEach((t) => t.stop());
            stream = null;
            return;
        }
        const el = videoEl.value;
        if (!el) {
            stop();
            return;
        }
        el.srcObject = stream;
        await el.play();
        if (stopped) return;
        starting.value = false;
        raf = requestAnimationFrame(tick);
    } catch (e: any) {
        stop();
        starting.value = false;
        const name = e?.name;
        error.value = name === 'NotAllowedError'
            ? '摄像头权限被拒绝。请在浏览器设置里允许本站使用摄像头后重试。'
            : name === 'NotFoundError' || name === 'OverconstrainedError'
                ? '没有找到可用的摄像头。'
            : e?.name === 'NotReadableError' || e?.name === 'AbortError'
                ? '摄像头暂时无法使用，请关闭其他正在使用摄像头的应用后重试。'
                : `无法启动摄像头:${e?.message ?? e}`;
    }
}

/**
 * 取一帧交给 jsQR。
 * 先缩到最大 640px 再取像素:1280×720 的 getImageData 每帧约 3.7MB,
 * 缩放后数据量降一个数量级,而二维码在这个分辨率下依然清晰可辨。
 */
function tick(): void {
    if (stopped) return;
    const el = videoEl.value;
    const canvas = canvasEl.value;

    if (el && canvas && el.readyState === el.HAVE_ENOUGH_DATA && el.videoWidth > 0) {
        const scale = Math.min(1, 640 / el.videoWidth);
        const w = Math.round(el.videoWidth * scale);
        const h = Math.round(el.videoHeight * scale);
        if (canvas.width !== w || canvas.height !== h) {
            canvas.width = w;
            canvas.height = h;
        }

        const ctx = canvas.getContext('2d', {willReadFrequently: true});
        if (ctx) {
            ctx.drawImage(el, 0, 0, w, h);
            const img = ctx.getImageData(0, 0, w, h);
            // dontInvert:教室里是黑底白字或白底黑字都常见,但反色尝试会让每帧成本翻倍。
            // 二维码按规范都是深色模块 + 浅色底,不开反色足够用。
            const code = jsQR(img.data, img.width, img.height, {inversionAttempts: 'dontInvert'});
            if (code?.data) {
                stop();
                emit('detected', code.data.trim());
                return;
            }
        }
    }
    raf = requestAnimationFrame(tick);
}

onMounted(start);
onBeforeUnmount(stop);
</script>

<template>
    <div class="scanner">
        <video ref="videoEl" playsinline muted/>
        <!-- 离屏画布:只用来取帧,不显示 -->
        <canvas ref="canvasEl" style="display: none"/>

        <div class="overlay">
            <div class="frame">
                <span class="corner tl"/><span class="corner tr"/>
                <span class="corner bl"/><span class="corner br"/>
            </div>
            <p class="tip">{{ tip }}</p>
            <p v-if="error" class="error">{{ error }}</p>
            <p v-else-if="starting" class="tip dim">正在启动摄像头…</p>
        </div>

        <button class="close" aria-label="关闭" @click="close">×</button>
    </div>
</template>

<style scoped>
.scanner {
    position: fixed;
    inset: 0;
    z-index: 200;
    background: #000;
    overflow: hidden;
}

.scanner video {
    width: 100%;
    height: 100%;
    object-fit: cover;
}

.overlay {
    position: absolute;
    inset: 0;
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: center;
    gap: 20px;
    /* 中间留出取景区域,四周压暗,让用户容易对准 */
    background: rgba(0, 0, 0, 0.5);
    pointer-events: none;
}

.frame {
    position: relative;
    width: 240px;
    height: 240px;
    /* 取景框内部透出实景:用一个内阴影反向"挖空"遮罩不现实,
       这里改为四角描边 + 半透明边框,视觉上足够形成对焦区 */
    border-radius: 16px;
    box-shadow: 0 0 0 2px rgba(255, 255, 255, 0.25) inset;
}

.corner {
    position: absolute;
    width: 28px;
    height: 28px;
    border: 3px solid #0a84ff;
}

.corner.tl { top: -1px; left: -1px; border-right: none; border-bottom: none; border-top-left-radius: 16px; }
.corner.tr { top: -1px; right: -1px; border-left: none; border-bottom: none; border-top-right-radius: 16px; }
.corner.bl { bottom: -1px; left: -1px; border-right: none; border-top: none; border-bottom-left-radius: 16px; }
.corner.br { bottom: -1px; right: -1px; border-left: none; border-top: none; border-bottom-right-radius: 16px; }

.tip {
    margin: 0;
    padding: 0 32px;
    color: #fff;
    font-size: 14px;
    text-align: center;
    text-shadow: 0 1px 4px rgba(0, 0, 0, 0.6);
}

.dim { opacity: 0.7; }

.error {
    margin: 0;
    padding: 0 32px;
    color: #ff9f0a;
    font-size: 13px;
    line-height: 1.6;
    text-align: center;
}

.close {
    position: absolute;
    top: max(16px, env(safe-area-inset-top));
    right: 16px;
    width: 40px;
    height: 40px;
    border: none;
    border-radius: 50%;
    background: rgba(0, 0, 0, 0.5);
    color: #fff;
    font-size: 26px;
    line-height: 1;
    cursor: pointer;
}
</style>
