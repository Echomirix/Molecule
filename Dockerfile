# 多阶段构建:先构建 教师端/管理后台前端,再构建服务器,最后合并
# 构建上下文 = 项目根目录

# ---- 阶段 1:构建前端(teacher → static) ----
FROM node:22-alpine AS teacher-build
WORKDIR /teacher
COPY teacher/package.json teacher/package-lock.json* ./
RUN npm ci --ignore-scripts || npm install --ignore-scripts
COPY teacher/ ./
RUN npm run build

# ---- 阶段 2:构建服务器 ----
FROM node:22-alpine AS server-build
WORKDIR /server
COPY server/package.json server/package-lock.json* ./
RUN npm ci --ignore-scripts || npm install --ignore-scripts
COPY server/tsconfig.json ./
COPY server/src ./src
RUN npm run build

# ---- 阶段 3:运行时 ----
FROM node:22-alpine
WORKDIR /app
ENV NODE_ENV=production

COPY server/package.json server/package-lock.json* ./
RUN npm ci --omit=dev --ignore-scripts || npm install --omit=dev --ignore-scripts

COPY --from=server-build /server/dist ./dist
COPY server/src/schema.sql ./src/schema.sql
# teacher 构建产物(vite outDir = ../server/public,即 /server/public)
COPY --from=teacher-build /server/public ./public

EXPOSE 3000
CMD ["node", "dist/index.js"]
