import { expect, test, Page } from '@playwright/test'
import type { picker } from '../src/picker'
import type { Anchor, Result } from '../src/anchor'
declare global {
  interface Window {
    LensPick: typeof picker
  }
}
async function start(page: Page, content: string) {
  await page.setContent(
    '<style>body{margin:110px 50px;font:24px sans-serif}table td,th{padding:16px}</style>' + content,
  )
  await page.addScriptTag({ path: 'dist/picker.js' })
  await page.evaluate(() => window.LensPick.begin())
}
async function finish(page: Page) {
  await page.keyboard.press('Enter')
  const r = await page.waitForFunction(() => window.LensPick.take())
  return (await r.jsonValue()) as Extract<Result, { anchor: Anchor }>
}
async function resolve(page: Page, a: Anchor) {
  return await page.evaluate((a) => window.LensPick.resolve(a), a)
}
test('changes in the right labeled card survive reorder; missing labels are not reassigned', async ({
  page,
}) => {
  const one = '<article><h2>Train</h2><span>20</span></article>'
  const two = '<article><h2>Car</h2><span>30</span></article>'
  await start(page, one + two)
  await page.locator('span').first().click()
  const { anchor, reading } = await finish(page)
  expect(reading.text).toBe('20')
  await page.evaluate(() => {
    document.body.innerHTML =
      '<div>ad</div><article><h2>Car</h2><span>20</span></article><article><h2>Train</h2><span>12</span></article>'
  })
  expect(await resolve(page, anchor)).toMatchObject({ reading: { text: '12' } })
  await page.evaluate(() => document.querySelectorAll('article')[1]!.remove())
  expect(await resolve(page, anchor)).toEqual({ error: 'missing' })
})
test('match both the row key and heading even if the order changes', async ({ page }) => {
  await start(
    page,
    '<table><tr><th>업체</th><th>가격</th></tr><tr><td>A</td><td>15</td></tr><tr><td>B</td><td>25</td></tr></table>',
  )
  await page.getByText('15').click()
  const data = await finish(page)
  expect(data.anchor).toMatchObject({ column: '가격', rowKey: 'A' })
  await page.evaluate(
    () =>
      (document.querySelector('table')!.innerHTML =
        '<tr><th>업체</th><th>재고</th><th>가격</th></tr><tr><td>B</td><td>12</td><td>23</td></tr><tr><td>A</td><td>2</td><td>19</td></tr>'),
  )
  expect(await resolve(page, data.anchor)).toMatchObject({ reading: { text: '19' } })
})
test('ambiguous replacement is rejected even at the old position', async ({ page }) => {
  await start(page, '<section><h2>Tennis</h2><b>Full</b></section>')
  await page.locator('b').click()
  const data = await finish(page)
  await page.evaluate(() => {
    const section = document.querySelector('section')!
    section.after(section.cloneNode(true))
  })
  expect(await resolve(page, data.anchor)).toEqual({ error: 'missing' })
})
test('select a table without a header in the data rows and move up/down', async ({ page }) => {
  await start(
    page,
    '<table id="hours"><thead><tr><th>시간</th><th>공석</th></tr></thead><tbody><tr><td>08:00</td><td>7</td></tr></tbody></table>',
  )
  await page.getByText('08:00').click()
  for (const k of ['=', '-', '=', '=', '=']) await page.keyboard.press(k)
  const { reading } = await finish(page)
  expect(reading).toMatchObject({ headers: ['시간', '공석'], rows: [['08:00', '7']], kind: 'list' })
})
test('drag inside a chart and nudge, recalculate after resize', async ({ page }) => {
  await start(page, '<canvas id="chart" width="500" height="200"></canvas>')
  await page.mouse.move(100, 140)
  await page.mouse.down()
  await page.mouse.move(200, 190)
  await page.mouse.up()
  await page.keyboard.press('ArrowRight')
  await page.keyboard.press('Shift+ArrowDown')
  const { reading, anchor } = await finish(page)
  expect(reading).toMatchObject({ text: '', kind: 'area', clip: { x: 101, y: 140, width: 100, height: 51 } })
  await page.evaluate(() => (document.querySelector('canvas')!.style.width = '250px'))
  expect(await resolve(page, anchor)).toMatchObject({ reading: { clip: { width: 50 } } })
})
test('picking does not trigger clicks or submit forms; cancel never returns content', async ({ page }) => {
  await start(
    page,
    '<form><input type=password value="not-for-lens"><button onclick="window.name=\'clicked\'">action</button></form>',
  )
  await page.getByText('action').click()
  await page.keyboard.press('=')
  await page.keyboard.press('Enter')
  await page.waitForTimeout(120)
  expect(await page.evaluate(() => [window.LensPick.take(), window.name])).toEqual([null, ''])
  await page.keyboard.press('Escape')
  expect(await (await page.waitForFunction(() => window.LensPick.take())).jsonValue()).toEqual({
    error: 'cancelled',
  })
})
test('the identity column may move on either side of the selected cell', async ({ page }) => {
  await start(page, '<table><tr><th>이름</th><th>상태</th></tr><tr><td>제주</td><td>열림</td></tr></table>')
  await page.getByText('열림').click()
  const { anchor } = await finish(page)
  expect(anchor.keyColumn).toBe('이름')
  await page.evaluate(
    () =>
      (document.querySelector('table')!.innerHTML =
        '<tr><th>상태</th><th>이름</th></tr><tr><td>제주</td><td>다른 행</td></tr><tr><td>마감</td><td>제주</td></tr>'),
  )
  expect(await resolve(page, anchor)).toMatchObject({ reading: { text: '마감' } })
  await page.evaluate(() => (document.querySelectorAll('th')[1]!.textContent = '상태'))
  expect(await resolve(page, anchor)).toEqual({ error: 'missing' })
})
test('class and wrapper hints distinguish repeated components; loading placeholders are not readings', async ({
  page,
}) => {
  const item = (id: string, value: string) =>
    '<div data-key="' + id + '"><span class="qty">' + value + '</span><span class="rank">23</span></div>'
  await start(page, item('a', '4') + item('b', '5'))
  await page.getByText('5', { exact: true }).click()
  const { anchor } = await finish(page)
  await page.evaluate((html) => (document.body.innerHTML = html), item('b', '8') + item('a', '5'))
  expect(await resolve(page, anchor)).toMatchObject({ reading: { text: '8' } })
  await page.evaluate(() => (document.querySelector('.qty')!.textContent = 'loading…'))
  expect(await resolve(page, anchor)).toEqual({ error: 'missing' })
  await page.evaluate((html) => (document.body.innerHTML = html), item('a', '5'))
  expect(await resolve(page, anchor)).toEqual({ error: 'missing' })
})
test('do not capture a private field floating over a sibling', async ({ page }) => {
  await start(page, '<h1>Admin</h1><div id="notice" style="height:50px">ready</div>')
  await page.locator('#notice').click()
  const { anchor } = await finish(page)
  await page.evaluate(() => {
    const box = document.querySelector('#notice')!.getBoundingClientRect()
    const input = document.createElement('input')
    input.setAttribute('aria-hidden', 'true')
    input.style.cssText = 'position:fixed;top:' + box.top + 'px;left:' + box.left + 'px'
    document.body.append(input)
  })
  expect(await resolve(page, anchor)).toEqual({ error: 'private' })
})
test('do not accept a different unlabelled div after all peers have disappeared', async ({ page }) => {
  await start(page, '<div>10</div><div>20</div>')
  await page.getByText('10', { exact: true }).click()
  const { anchor } = await finish(page)
  await page.evaluate(() => document.querySelector('div')!.remove())
  expect(await resolve(page, anchor)).toEqual({ error: 'missing' })
})
test('page-dispatched input cannot confirm a selection', async ({ page }) => {
  await start(page, '<button id="plain">choose</button>')
  await page.evaluate(() => {
    const rect = document.querySelector('button')!.getBoundingClientRect()
    for (const type of ['pointerdown', 'pointerup'])
      document.dispatchEvent(new PointerEvent(type, { clientX: rect.left + 4, clientY: rect.top + 4 }))
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }))
  })
  await page.waitForTimeout(100)
  expect(await page.evaluate(() => window.LensPick.take())).toBeNull()
  await page.getByText('choose').click()
  expect((await finish(page)).reading.text).toBe('choose')
})
test('the selected content must remain unchanged through preview', async ({ page }) => {
  await start(page, '<div id="target">50</div>')
  await page.locator('#target').click()
  await page.keyboard.press('Enter')
  await page.evaluate(() => (document.querySelector('#target')!.textContent = 'other'))
  expect(await (await page.waitForFunction(() => window.LensPick.take())).jsonValue()).toEqual({
    error: 'changed',
  })
})
test('a crop crossing siblings follows a stable element through an ad insertion', async ({ page }) => {
  await start(
    page,
    '<div id="label" style="height:48px;width:160px">A</div><div id="price" style="height:50px">20</div>',
  )
  await page.mouse.move(60, 120)
  await page.mouse.down()
  await page.mouse.move(172, 200)
  await page.mouse.up()
  const { reading, anchor } = await finish(page)
  expect(anchor.offset).toBeTruthy()
  expect(reading.kind).toBe('area')
  await page.evaluate(() =>
    document.body.insertAdjacentHTML('afterbegin', '<div style="height:120px">ad</div>'),
  )
  expect(await resolve(page, anchor)).toMatchObject({
    reading: { clip: { x: 60, y: 240, width: 112, height: 80 } },
  })
  await page.evaluate(() => (document.querySelector<HTMLElement>('#label')!.style.width = '90px'))
  expect(await resolve(page, anchor)).toEqual({ error: 'missing' })
})
test('a modal covering an otherwise unchanged control prevents capture', async ({ page }) => {
  await start(page, '<span id="quantity">28</span>')
  await page.locator('#quantity').click()
  const { anchor } = await finish(page)
  await page.evaluate(() =>
    document.body.insertAdjacentHTML(
      'beforeend',
      '<div role="dialog" style="position:fixed;inset:0;background:white">Consent</div>',
    ),
  )
  expect(await resolve(page, anchor)).toEqual({ error: 'covered' })
})

test('a style or common parent cannot identify a replacement even when originally unique', async ({
  page,
}) => {
  await start(page, '<main id="stock"><article><p>A</p><span class="amount">12석</span></article></main>')
  await page.getByText('12석').click()
  const { anchor } = await finish(page)
  expect(anchor.autoEligible).toBe(false)
  await page.evaluate(
    () => (document.querySelector('article')!.innerHTML = '<p>B</p><span class="amount">23석</span>'),
  )
  for (const autoEligible of [false, undefined, true])
    expect(await resolve(page, { ...anchor, autoEligible })).toEqual({ error: 'missing' })
})

test('ambiguous selection stays manual after a peer is removed', async ({ page }) => {
  await start(
    page,
    '<article><h2>Room</h2><span>12석</span></article><article><h2>Room</h2><span>23석</span></article>',
  )
  await page.getByText('12석').click()
  const { anchor } = await finish(page)
  expect(anchor.autoEligible).toBe(false)
  await page
    .locator('article')
    .first()
    .evaluate((e) => e.remove())
  expect(await resolve(page, anchor)).toEqual({ error: 'missing' })
})

test('give explicit recovery reasons for a placeholder or duplicate, even if only one is numeric', async ({
  page,
}) => {
  await start(page, '<article><h2>Room</h2><span>12석</span></article>')
  await page.getByText('12석').click()
  const { anchor } = await finish(page)
  expect(anchor.autoEligible).toBe(true)
  const lookup = () => page.evaluate((a) => window.LensPick.resolve(a, false, true), anchor)
  await page.locator('span').evaluate((e) => (e.textContent = 'Loading…'))
  expect(await lookup()).toEqual({ error: 'loading' })
  await page.evaluate(() =>
    document.body.insertAdjacentHTML('beforeend', '<article><h2>Room</h2><span>23석</span></article>'),
  )
  expect(await lookup()).toEqual({ error: 'ambiguous' })
})

test('locate stays accurate and responsive across a large table DOM', async ({ page }) => {
  const rows = Array.from(
    { length: 250 },
    (_, i) => `<tr><td>Item-${i}</td><td>${i * 3}</td><td>ok</td><td>zone-${i % 5}</td></tr>`,
  ).join('')
  await start(
    page,
    `<table><thead><tr><th>Name</th><th>Qty</th><th>State</th><th>Zone</th></tr></thead><tbody>${rows}</tbody></table>`,
  )
  await page.getByText('Item-180').click()
  const { anchor } = await finish(page)
  expect(anchor.autoEligible).toBe(true)
  const resolved = await page.evaluate((a) => {
    const t0 = performance.now()
    const res = window.LensPick.resolve(a, false, true)
    return { res, ms: performance.now() - t0 }
  }, anchor)
  expect('reading' in resolved.res && resolved.res.reading.text).toBe('Item-180')
  expect(resolved.ms).toBeLessThan(500)
})

test('select and re-resolve an ARIA grid table and reject duplicate ARIA headers', async ({ page }) => {
  await start(
    page,
    `<section><h2>Study Rooms</h2>
     <div id="grid" role="grid">
       <div role="row"><div role="columnheader">Room</div><div role="columnheader">Status</div></div>
       <div role="row"><div role="gridcell">Pine</div><div role="gridcell">Open</div></div>
       <div role="row"><div role="gridcell">Birch</div><div role="gridcell">Full</div></div>
     </div></section>`,
  )
  await page.getByText('Pine').click()
  await page.keyboard.press('=')
  await page.keyboard.press('=')
  const { anchor, reading } = await finish(page)
  expect(anchor.autoEligible).toBe(true)
  expect(reading.kind).toBe('list')
  expect(reading.headers).toEqual(['Room', 'Status'])
  expect(reading.rows).toEqual([
    ['Pine', 'Open'],
    ['Birch', 'Full'],
  ])
  await page.evaluate(() => {
    const cells = document.querySelectorAll('[role="columnheader"]')
    cells[1]!.textContent = 'Room'
  })
  const bad = await page.evaluate((a) => window.LensPick.resolve(a, false, true), anchor)
  expect(bad).toEqual({ error: 'schema' })
})

test('select a definition list dl as key-value rows', async ({ page }) => {
  await start(
    page,
    '<section><h2>System</h2><dl id="specs"><dt>CPU</dt><dd>12%</dd><dt>RAM</dt><dd>4.2 GB</dd></dl></section>',
  )
  await page.getByText('CPU').click()
  await page.keyboard.press('=')
  const { anchor, reading } = await finish(page)
  expect(anchor.autoEligible).toBe(true)
  expect(reading.kind).toBe('list')
  expect(reading.rows).toEqual([
    ['CPU', '12%'],
    ['RAM', '4.2 GB'],
  ])
})

test('live picker HUD indicates auto-refresh readiness before preview', async ({ page }) => {
  await start(
    page,
    '<article><h2>Seats</h2><span id="ok">12</span></article><main><div><span>99</span></div></main>',
  )
  await page.getByText('12').click()
  const hudOk = await page.evaluate(() => {
    const host = document.querySelector('[data-lens-menu]')!
    return host.isConnected
  })
  expect(hudOk).toBe(true)
  await page.keyboard.press('Escape')
})

test('hidden or offscreen password inputs do not trigger auth error while visible login inputs do', async ({
  page,
}) => {
  await start(
    page,
    `<article><h2>Seats</h2><span id="ok">18</span></article>
     <div style="opacity:0"><input type="password" value="hidden-modal"></div>
     <input type="password" style="position:fixed;left:-2000px;top:10px" value="offscreen">`,
  )
  await page.locator('#ok').click()
  const { anchor } = await finish(page)
  const ok = await page.evaluate((a) => window.LensPick.resolve(a, false, true, true), anchor)
  expect(ok).toMatchObject({ reading: { text: '18' } })
  await page.evaluate(() => {
    const visible = document.createElement('input')
    visible.type = 'password'
    document.body.appendChild(visible)
  })
  const auth = await page.evaluate((a) => window.LensPick.resolve(a, false, true, true), anchor)
  expect(auth).toEqual({ error: 'auth' })
})

test('select and re-resolve elements inside open Shadow DOM while preserving uniqueness', async ({
  page,
}) => {
  await start(page, '<div id="mount"></div>')
  await page.evaluate(() => {
    const mount = document.getElementById('mount')!
    const cardA = document.createElement('stock-card')
    cardA.id = 'alpha'
    const shadowA = cardA.attachShadow({ mode: 'open' })
    shadowA.innerHTML = '<style>span{display:inline-block;padding:8px}</style><span class="val">42</span>'
    const cardB = document.createElement('stock-card')
    cardB.id = 'beta'
    const shadowB = cardB.attachShadow({ mode: 'open' })
    shadowB.innerHTML = '<style>span{display:inline-block;padding:8px}</style><span class="val">99</span>'
    mount.append(cardA, cardB)
  })
  const box = await page.evaluate(() => {
    const r = document.getElementById('alpha')!.shadowRoot!.querySelector('span')!.getBoundingClientRect()
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 }
  })
  await page.mouse.click(box.x, box.y)
  const { anchor, reading } = await finish(page)
  expect(reading.text).toBe('42')
  expect(anchor.autoEligible).toBe(true)
  expect(anchor.shadowHosts).toEqual(['stock-card[id=alpha]'])

  await page.evaluate(() => {
    const mount = document.getElementById('mount')!
    const alpha = document.getElementById('alpha')!
    alpha.shadowRoot!.querySelector('span')!.textContent = '58'
    mount.append(alpha)
  })
  expect(await resolve(page, anchor)).toMatchObject({ reading: { text: '58' } })

  // Duplicate element inside the same shadow host must become ambiguous.
  await page.evaluate(() => {
    const shadow = document.getElementById('alpha')!.shadowRoot!
    const dup = document.createElement('span')
    dup.className = 'val'
    dup.textContent = '77'
    shadow.appendChild(dup)
  })
  const amb = await page.evaluate((a) => window.LensPick.resolve(a, false, true), anchor)
  expect(amb).toEqual({ error: 'ambiguous' })
})
