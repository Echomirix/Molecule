import {readFileSync} from 'node:fs';
import {test} from 'node:test';
import assert from 'node:assert/strict';
import ts from 'typescript';

// 执行扫描组件的实际控制逻辑；摄像头、视频和帧循环由测试提供。
const component = readFileSync(new URL('../src/components/QrScanner.vue', import.meta.url), 'utf8');
const script = component.match(/<script[^>]*>([\s\S]*?)<\/script>/)[1].replace(/^import .*;\r?$/gm, '');
const {outputText} = ts.transpileModule(script, {compilerOptions:{target:ts.ScriptTarget.ES2022}});
const factory = new Function('jsQR','ref','onMounted','onBeforeUnmount','defineEmits','defineProps','withDefaults',
  outputText + '\nreturn {start,close,stop,tick,videoEl,canvasEl,error};');

function setup(t, getUserMedia, decoded = null) {
  const keys = ['navigator','requestAnimationFrame','cancelAnimationFrame'];
  const original = new Map(keys.map(key=>[key,Object.getOwnPropertyDescriptor(globalThis,key)]));
  const frames = new Map();
  let frameId = 0;
  Object.defineProperty(globalThis,'navigator',{configurable:true,value:{mediaDevices:getUserMedia?{getUserMedia}:undefined}});
  globalThis.requestAnimationFrame = callback=>{frames.set(++frameId,callback);return frameId;};
  globalThis.cancelAnimationFrame = id=>frames.delete(id);
  t.after(()=>{for(const key of keys){const descriptor=original.get(key);if(descriptor)Object.defineProperty(globalThis,key,descriptor);else delete globalThis[key];}});
  const events = [];
  let unmount;
  const controller = factory(()=>decoded,v=>({value:v}),()=>{},callback=>{unmount=callback;},()=>((...args)=>events.push(args)),()=>({}),()=>({}));
  controller.videoEl.value = {srcObject:null,play:async()=>{},readyState:4,HAVE_ENOUGH_DATA:4,videoWidth:640,videoHeight:480};
  controller.canvasEl.value = {getContext:()=>({drawImage(){},getImageData:()=>({data:new Uint8ClampedArray(4),width:1,height:1})})};
  return {...controller,frames,events,unmount:()=>unmount()};
}

function stream() {
  let stopped = 0;
  return {getTracks:()=>[{stop(){stopped++;}}],get stopped(){return stopped;}};
}

test('关闭等待授权的扫码器后，迟到的摄像头流也立即释放', async t=>{
  let resolve;
  const camera = stream();
  const controller = setup(t,()=>new Promise(done=>{resolve=done;}));
  const pending = controller.start();
  controller.close();
  resolve(camera);
  await pending;
  assert.equal(camera.stopped,1);
  assert.equal(controller.frames.size,0);
  assert.deepEqual(controller.events,[['close']]);
});

test('视频播放启动失败时停止已获取的摄像头', async t=>{
  const camera = stream();
  const controller = setup(t,async()=>camera);
  controller.videoEl.value.play=async()=>{throw Object.assign(new Error('play failed'),{name:'AbortError'});};
  await controller.start();
  assert.equal(camera.stopped,1);
  assert.equal(controller.videoEl.value.srcObject,null);
  assert.equal(controller.frames.size,0);
  assert.match(controller.error.value,/摄像头暂时无法使用/);
});

test('识别成功只发送一次结果，同时停止摄像头和帧循环', async t=>{
  const camera = stream();
  const token = 'a'.repeat(64);
  const controller = setup(t,async()=>camera,{data:` ${token} `});
  await controller.start();
  controller.tick();
  controller.tick();
  controller.unmount();
  assert.equal(camera.stopped,1);
  assert.equal(controller.frames.size,0);
  assert.deepEqual(controller.events,[['detected',token]]);
});

test('直接关闭活动扫码器立即释放流，卸载不会重复停止', async t=>{
  const camera = stream();
  const controller = setup(t,async()=>camera);
  await controller.start();
  controller.close();
  controller.unmount();
  assert.equal(camera.stopped,1);
  assert.equal(controller.frames.size,0);
});

test('摄像头权限拒绝和不安全上下文有明确提示', async t=>{
  const controller = setup(t,async()=>{throw Object.assign(new Error('denied'),{name:'NotAllowedError'});});
  await controller.start();
  assert.match(controller.error.value,/权限被拒绝/);
  assert.equal(controller.frames.size,0);
});

test('没有安全摄像头接口时允许改用输入绑定码', async t=>{
  const controller = setup(t,null);
  await controller.start();
  assert.match(controller.error.value,/HTTPS.*输入绑定码/);
  assert.equal(controller.frames.size,0);
});
