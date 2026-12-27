import { defineConfig } from '@playwright/test'
export default defineConfig({
  testDir: './tests',
  workers: 1,
  retries: 0,
  timeout: 45000,
  use: { browserName: 'chromium', viewport: { width: 960, height: 680 }, deviceScaleFactor: 1.25 },
  reporter: [['line'], ['junit', { outputFile: 'test-results/web.xml' }]],
})
