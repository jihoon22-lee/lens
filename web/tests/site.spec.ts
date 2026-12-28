import { test, expect } from '@playwright/test'
import { pathToFileURL } from 'node:url'
import { resolve } from 'node:path'

const viewports: readonly (readonly [number, number])[] = [
  [360, 800],
  [768, 1024],
  [1440, 960],
]
for (const [width, height] of viewports) {
  test('guide and privacy page fit the viewport at ' + width + 'px', async ({ page }) => {
    const failures: string[] = []
    page.on('pageerror', (e) => failures.push(e.message))
    page.on('requestfailed', (r) => failures.push(r.url()))
    page.on('console', (entry) => {
      if (entry.type() === 'error') failures.push(entry.text())
    })
    await page.setViewportSize({ width, height })
    await page.emulateMedia({ colorScheme: width === 768 ? 'dark' : 'light' })
    await page.goto(pathToFileURL(resolve('../docs/site/index.html')).href)
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
    await page.locator('#tour').scrollIntoViewIfNeeded()
    await expect
      .poll(() => page.evaluate(() => [...document.images].every((image) => image.naturalWidth > 0)))
      .toBeTruthy()
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width)
    await page.evaluate(() => window.scrollTo(0, 0))
    if (process.env.LENS_SITE_CAPTURE)
      await page.screenshot({
        path: resolve(process.env.LENS_SITE_CAPTURE, 'home-' + width + '.png'),
        fullPage: true,
      })
    await page.getByRole('link', { name: '개인정보', exact: true }).click()
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('개인정보 처리 안내')
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width)
    expect(failures).toEqual([])
  })
}
