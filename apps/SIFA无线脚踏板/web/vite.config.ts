import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';

// base './' so dist/ works from any static host or path
export default defineConfig({
  base: './',
  plugins: [vue()],
  build: { target: 'es2022', sourcemap: false },
  test: { environment: 'node', include: ['tests/**/*.test.ts'] },
} as any);
