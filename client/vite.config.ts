import {defineConfig} from 'vite';
import vue from '@vitejs/plugin-vue';

export default defineConfig({
    plugins: [vue()],
    build: {
        // 构建产物直接输出到 server/public,由 Node 服务托管
        outDir: '../server/public',
        emptyOutDir: true,
        rollupOptions: {
            input: {
                main: 'index.html',   // C 端(PWA)
                admin: 'admin.html',  // 电教后台
            },
        },
    },
    server: {
        proxy: {
            '/api': 'http://127.0.0.1:3000',
            '/ws': {target: 'ws://127.0.0.1:3000', ws: true},
        },
    },
});
