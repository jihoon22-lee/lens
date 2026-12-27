// Produce listing images from the bundled demo and the actual unpacked extension.
import { chromium } from '@playwright/test'
import { createServer } from 'node:http'
import { once } from 'node:events'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'

const profile = await mkdtemp(join(tmpdir(), 'lens-listing-'))
const demo = await readFile('../src/Lens.Desktop/Example/index.html')
const extension = resolve('dist/extension')
const fixture = createServer((_, res) => {
  res.setHeader('Content-Type', 'text/html; charset=utf-8')
  res.end(demo)
})
fixture.listen(0, '127.0.0.1')
await once(fixture, 'listening')
try {
  const ctx = await chromium.launchPersistentContext(profile, {
    channel: 'chromium',
    headless: true,
    viewport: { width: 1280, height: 800 },
    deviceScaleFactor: 1,
    args: [
      '--enable-unsafe-extension-debugging',
      '--disable-extensions-except=' + extension,
      '--load-extension=' + extension,
    ],
  })
  try {
    ctx.setDefaultTimeout(15_000)
    const worker = ctx.serviceWorkers()[0] ?? (await ctx.waitForEvent('serviceworker'))
    const page = ctx.pages()[0]
    await page.goto('http://127.0.0.1:' + fixture.address().port)
    await page.clock.setFixedTime(new Date('2026-12-20T02:05:00Z'))
    await page.reload()
    const devtools = await ctx.browser().newBrowserCDPSession()
    const { targetInfos } = await devtools.send('Target.getTargets', { filter: [{ type: 'tab' }] })
    const tab = targetInfos.find((t) => t.url === page.url())
    const id = new URL(worker.url()).host
    for (const [file, selector] of [
      ['value', '#free'],
      ['table', '#meeting'],
    ]) {
      await devtools.send('Extensions.triggerAction', { id, targetId: tab.targetId })
      await page.locator('[data-lens-menu]').waitFor({ state: 'attached' })
      await page.locator(selector).click()
      if (selector === '#meeting') {
        for (let i = 0; i < 3; i++) await page.keyboard.press('=')
      }
      await page.screenshot({ path: 'store/' + file + '.png', animations: 'disabled' })
      await page.keyboard.press('Escape')
    }
    const mark =
      'data:image/png;base64,' + (await readFile(join(extension, 'icon128.png'))).toString('base64')
    const promo = await ctx.newPage()
    await promo.setViewportSize({ width: 440, height: 280 })
    await promo.setContent(
      '<!doctype html><style>body{margin:0;display:grid;place-content:center;height:100vh;text-align:center;background:radial-gradient(ellipse at 50% 96%,#184a48,#102536 75%);color:#f7fffb;font:600 19px "Segoe UI","Malgun Gothic",sans-serif}div{display:flex;align-items:center;justify-content:center;gap:16px;font-size:62px;letter-spacing:-2px}p{margin:22px 0 2px;color:#c3fae3;letter-spacing:-.4px}</style><div><img width=76 height=76 src="' +
        mark +
        '">lens</div><p>자주 보는 웹 조각을 바탕화면에</p>',
    )
    await promo.screenshot({ path: 'store/promo.png' })
  } finally {
    await ctx.close()
  }
} finally {
  fixture.close()
  await rm(profile, { recursive: true, force: true })
}
