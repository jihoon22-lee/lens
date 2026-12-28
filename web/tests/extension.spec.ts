import { test, expect, chromium } from '@playwright/test'
import { mkdtemp, writeFile, mkdir, rm, readFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { createServer } from 'node:http'
import { AddressInfo } from 'node:net'
import { execFile } from 'node:child_process'
import { promisify } from 'node:util'

const id = 'odggmmhghicmojjnipffbdgleonhkinc'
test('Chrome action → isolated selection → native messaging transfers only the clip', async () => {
  const windows = process.platform === 'win32' && !!process.env.LENS_QA_VERIFY
  test.skip(process.platform !== 'linux' && !windows, 'Use the isolated installer test for Windows')
  if (windows) test.setTimeout(210_000)
  const root = await mkdtemp(join(tmpdir(), 'lens-chrome-'))
  let closed = false
  const web = createServer((request, res) => {
    res.setHeader('Content-Type', 'text/html; charset=utf-8')
    res.setHeader('Cache-Control', 'no-store')
    if (request.url === '/manual') {
      res.end(
        '<style>body{padding:80px}</style>' +
          (closed ? '' : '<article><p>A</p><div class="amount">12석</div></article>') +
          '<article><p>B</p><div class="amount">23석</div></article>',
      )
      return
    }
    const count = request.url === '/second' ? 14 : 12
    const seats = (closed ? count + 1 : count) + '석'
    res.end(
      '<style>body{padding:80px}#seats{font-size:30px;background:#8feedd;width:180px;height:60px}</style>' +
        '<h1>Room A</h1><div id="seats">' +
        seats +
        '</div><p>NOT_IN_CLIP</p>',
    )
  })
  try {
    await new Promise<void>((resolve) => web.listen(0, '127.0.0.1', resolve))
    const port = (web.address() as AddressInfo).port
    const profile = join(root, 'data')
    const native = join(profile, 'NativeMessagingHosts')
    await mkdir(native, { recursive: true })
    const host = join(root, 'receive.py')
    await writeFile(
      host,
      [
        '#!/usr/bin/env python3',
        'import struct, pathlib, sys',
        'src=sys.stdin.buffer',
        'length=struct.unpack("<I",src.read(4))[0]',
        'pathlib.Path(__file__).with_name("received.json").write_bytes(src.read(length))',
        'reply=b\'{"ok":true}\'',
        'sys.stdout.buffer.write(struct.pack("<I",len(reply))+reply)',
      ].join('\n'),
      { mode: 0o700 },
    )
    await writeFile(
      join(native, 'io.github.lens.widgets.json'),
      JSON.stringify({
        name: 'io.github.lens.widgets',
        description: 'lens test',
        path: host,
        type: 'stdio',
        allowed_origins: ['chrome-extension://' + id + '/'],
      }),
    )
    const ext = windows
      ? join(process.env.LOCALAPPDATA!, 'Programs', 'LensWidgets-QA', 'app', 'extension')
      : resolve('dist/extension')
    if (windows) expect(await readFile(join(ext, 'worker.js'), 'utf8')).toContain('io.github.lens.widgets_qa')
    console.log('Starting isolated Chrome')
    const context = await chromium.launchPersistentContext(profile, {
      channel: 'chromium',
      headless: true,
      deviceScaleFactor: 1.25,
      args: [
        '--enable-unsafe-extension-debugging',
        '--disable-extensions-except=' + ext,
        '--load-extension=' + ext,
      ],
    })
    try {
      context.setDefaultTimeout(15000)
      console.log('Waiting for extension service worker')
      const worker = context.serviceWorkers()[0] ?? (await context.waitForEvent('serviceworker'))
      await expect.poll(() => worker.evaluate(() => chrome.action.onClicked.hasListeners())).toBe(true)
      const tab = context.pages()[0]!
      await tab.goto('http://127.0.0.1:' + port)
      const browser = await context.browser()!.newBrowserCDPSession()
      const { targetInfos } = await browser.send('Target.getTargets', { filter: [{ type: 'tab' }] })
      const targetInfo = targetInfos.find((t) => t.url === tab.url())!
      expect(targetInfo).toBeTruthy()
      console.log('Triggering extension action')
      await browser.send('Extensions.triggerAction', { id, targetId: targetInfo.targetId })
      await expect(tab.locator('[data-lens-menu]')).toHaveCount(1)
      await tab.locator('#seats').click()
      await tab.keyboard.press('Enter')
      console.log('Waiting for the native host reply')
      await expect(tab.getByRole('status')).toContainText('미리보기', { timeout: 15000 })
      async function manualPick() {
        const manual = await context.newPage()
        if (!tab.isClosed()) await tab.close()
        await manual.bringToFront()
        await manual.goto('http://127.0.0.1:' + port + '/manual')
        const current = (
          await browser.send('Target.getTargets', { filter: [{ type: 'tab' }] })
        ).targetInfos.find((t) => t.url === manual.url())!
        await browser.send('Extensions.triggerAction', { id, targetId: current.targetId })
        await expect(manual.locator('[data-lens-menu]')).toHaveCount(1, { timeout: 15000 })
        await manual.getByText('12석').click()
        await manual.keyboard.press('Enter')
        await expect(manual.getByRole('status')).toContainText('미리보기')
        await manual.close()
      }
      if (windows) {
        console.log('Queueing a second selection while the first preview is open')
        const second = await context.newPage()
        await tab.close()
        await second.goto('http://127.0.0.1:' + port + '/second')
        const next = (
          await browser.send('Target.getTargets', { filter: [{ type: 'tab' }] })
        ).targetInfos.find((t) => t.url === second.url())!
        await browser.send('Extensions.triggerAction', { id, targetId: next.targetId })
        await expect(second.locator('[data-lens-menu]')).toHaveCount(1)
        await second.locator('#seats').click()
        await second.keyboard.press('Enter')
        await expect(second.getByRole('status')).toContainText('미리보기', { timeout: 15000 })
        await context.newPage()
        await second.close()
        await manualPick()
        closed = true
        console.log('Both source tabs closed, verifying the installed app')
        const { stdout } = await promisify(execFile)(process.env.LENS_QA_VERIFY!, ['--verify-import'], {
          timeout: 165_000,
        })
        expect(stdout).toContain('PASS')
        console.log(stdout)
        return
      }
      const raw = await readFile(join(root, 'received.json'), 'utf8')
      const data = JSON.parse(raw)
      expect(raw).not.toContain('NOT_IN_CLIP')
      expect(data.anchor.attrs.id).toBe('seats')
      expect(data).toMatchObject({ version: 2, autoEligible: true, anchor: { autoEligible: true } })
      expect(data.reading.text).toBe('12석')
      const png = Buffer.from(data.image, 'base64')
      const width = png.readUInt32BE(16),
        height = png.readUInt32BE(20)
      // Chrome's capture scale can differ from the emulated page's devicePixelRatio.
      expect(width / height).toBe(3)
      expect(width).toBeGreaterThanOrEqual(180)
      const corners = await tab.evaluate(async (data) => {
        const image = await createImageBitmap(await (await fetch('data:image/png;base64,' + data)).blob())
        const g = new OffscreenCanvas(image.width, image.height).getContext('2d')!
        g.drawImage(image, 0, 0)
        const pts: readonly (readonly [number, number])[] = [
          [3, 3],
          [image.width - 4, 3],
          [3, image.height - 4],
          [image.width - 4, image.height - 4],
        ]
        return pts.map(([x, y]) => Array.from(g.getImageData(x, y, 1, 1).data))
      }, data.image)
      expect(corners).toEqual(Array(4).fill([143, 238, 221, 255]))
      await context.newPage()
      await manualPick()
      await manualPick()
      const manual = JSON.parse(await readFile(join(root, 'received.json'), 'utf8'))
      expect(manual).toMatchObject({
        version: 2,
        autoEligible: false,
        anchor: { autoEligible: false },
        reading: { text: '12석' },
      })
    } finally {
      console.log('Closing Chrome')
      await context.close()
    }
  } finally {
    web.close()
    await rm(root, { recursive: true, force: true })
  }
})
