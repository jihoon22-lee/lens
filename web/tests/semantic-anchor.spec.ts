import { expect, test, Page } from '@playwright/test'
import type { picker } from '../src/picker'
import type { Anchor, HealingCandidate, Result } from '../src/anchor'

declare global {
  interface Window {
    LensPick: typeof picker
  }
}

async function load(page: Page, content: string) {
  await page.setContent('<style>body{margin:40px;font:18px sans-serif}section{margin:16px}</style>' + content)
  await page.addScriptTag({ path: 'dist/picker.js' })
}

test('fingerprint captures label, role, pattern, unit and domDigest', async ({ page }) => {
  await load(page, '<article><h2>남은 좌석</h2><span id="seats">12석</span></article>')
  await page.evaluate(() => window.LensPick.begin())
  await page.locator('#seats').click()
  await page.keyboard.press('Enter')
  const r = await page.waitForFunction(() => window.LensPick.take())
  const picked = (await r.jsonValue()) as Extract<Result, { anchor: Anchor }>
  expect(picked.anchor.semantic).toBeTruthy()
  expect(picked.anchor.semantic?.nearbyLabel).toContain('남은 좌석')
  expect(picked.anchor.semantic?.valuePattern).toBe('INT_UNIT')
  expect(picked.anchor.semantic?.unitHint).toBe('석')
  expect(picked.anchor.semantic?.domDigest).toMatch(/^[0-9a-f]{16}$/)
})

test('extractCandidates finds uniquely re-resolvable replacement after markup churn and skips ambiguous nodes', async ({
  page,
}) => {
  await load(page, '<section><h2>잔여 석</h2><strong id="old-seats">12석</strong></section>')
  await page.evaluate(() => window.LensPick.begin())
  await page.locator('#old-seats').click()
  await page.keyboard.press('Enter')
  const r = await page.waitForFunction(() => window.LensPick.take())
  const picked = (await r.jsonValue()) as Extract<Result, { anchor: Anchor }>

  // Replace markup: old id is gone, one unique labeled replacement exists,
  // plus two identical unlabeled duplicate cards that must NOT be proposed.
  await page.evaluate(() => {
    document.body.innerHTML =
      '<div class="dup"><span>99석</span></div>' +
      '<div class="dup"><span>99석</span></div>' +
      '<main><article data-testid="seat-card"><h2>잔여 석</h2><span data-testid="seat-value">8석</span></article></main>'
  })
  expect(await page.evaluate((a) => window.LensPick.resolve(a), picked.anchor)).toEqual({
    error: 'missing',
  })

  const extracted = (await page.evaluate((a) => window.LensPick.extractCandidates(a, 12), picked.anchor)) as {
    domDigest: string
    candidates: HealingCandidate[]
  }
  expect(extracted.domDigest).toMatch(/^[0-9a-f]{16}$/)
  expect(extracted.candidates.length).toBeGreaterThanOrEqual(1)
  expect(extracted.candidates[0]!.previewReading.text).toBe('8석')
  expect(extracted.candidates[0]!.proposedAnchor.autoEligible).toBe(true)
  expect(extracted.candidates.every((c) => c.previewReading.text !== '99석')).toBe(true)
})

test('extractCandidates traverses Open Shadow DOM', async ({ page }) => {
  await load(page, '<div id="host"></div>')
  await page.evaluate(() => {
    const host = document.getElementById('host')!
    const sr = host.attachShadow({ mode: 'open' })
    sr.innerHTML = '<section><h2>현재 환율</h2><span data-id="rate">1,350원</span></section>'
  })
  const staleAnchor: Anchor = {
    v: 1,
    tag: 'span',
    path: 'span#gone',
    attrs: { id: 'gone' },
    label: '현재 환율',
    title: '현재 환율',
    rowKey: '',
    column: '',
    headers: [],
    parentId: '',
    kind: 'value',
    region: null,
    viewport: [1200, 800],
    numeric: true,
    semantic: {
      nearbyLabel: '현재 환율',
      role: 'span',
      valuePattern: 'CURRENCY_KRW',
      unitHint: '원',
      ancestorRoles: ['section'],
      siblingContext: '',
      lastKnownText: '1,340원',
      normBox: [0.2, 0.2, 0.1, 0.05],
      domDigest: '0000000000000000',
    },
  }
  const extracted = (await page.evaluate((a) => window.LensPick.extractCandidates(a, 12), staleAnchor)) as {
    domDigest: string
    candidates: HealingCandidate[]
  }
  expect(extracted.candidates.length).toBeGreaterThanOrEqual(1)
  expect(extracted.candidates[0]!.previewReading.text).toBe('1,350원')
  expect(extracted.candidates[0]!.proposedAnchor.shadowHosts?.length).toBeGreaterThanOrEqual(1)
})
