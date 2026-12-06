import { defineConfig } from 'vitest/config';

export default defineConfig({
  define: { __UIX_TEST__: 'false' },
  test: {
    environment: 'node',
    include: ['src/**/*.test.ts', 'scripts/**/*.test.ts'],
    restoreMocks: true,
  },
});
