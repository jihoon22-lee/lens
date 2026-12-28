import type { Result } from './anchor'

type Pick = {
  op: 'pick'
  url: string
  result: Extract<Result, { anchor: unknown }>
  viewport: { x: number; y: number; width: number; height: number; w: number; h: number }
}
chrome.action.onClicked.addListener(async (tab) => {
  if (tab.id === undefined) return
  try {
    if (!/^https?:\/\//i.test(tab.url ?? '')) throw Error()
    await chrome.action.setBadgeText({ tabId: tab.id, text: '' })
    await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ['extension.js'] })
  } catch {
    await chrome.action.setBadgeText({ tabId: tab.id, text: '!' })
    await chrome.action.setTitle({ tabId: tab.id, title: '일반 웹페이지에서 lens를 실행하세요.' })
  }
})

async function encode(blob: Blob) {
  const bytes = new Uint8Array(await blob.arrayBuffer())
  const chunks: string[] = []
  for (let i = 0; i < bytes.length; i += 8192)
    chunks.push(String.fromCharCode(...bytes.subarray(i, i + 8192)))
  return btoa(chunks.join(''))
}
// Chrome limits captures across all tabs in the extension. Queue the actual
// capture and revalidate the tab, document and selection after waiting.
let captureQueue = Promise.resolve()
let lastCapture = 0
type CaptureCheck = 'ok' | 'tab' | 'scroll' | 'changed'
const captureErrors: Record<Exclude<CaptureCheck, 'ok'>, string> = {
  tab: '캡처 중 다른 탭으로 전환되었거나 주소가 바뀌었습니다. 다시 선택해 주세요.',
  scroll: '캡처 중 화면 크기나 스크롤 위치가 바뀌었습니다. 다시 선택해 주세요.',
  changed: '캡처 중 선택한 내용이 바뀌었습니다. 다시 선택해 주세요.',
}

function capture(windowId: number, current: () => Promise<CaptureCheck>) {
  const work = captureQueue.then(async () => {
    for (let attempt = 0; ; attempt++) {
      const wait = 550 - (Date.now() - lastCapture)
      if (wait > 0) await new Promise((resolve) => setTimeout(resolve, Math.min(wait, 550)))
      const state = await current()
      if (state !== 'ok') throw Error(captureErrors[state])
      lastCapture = Date.now()
      try {
        return await chrome.tabs.captureVisibleTab(windowId, { format: 'png' })
      } catch (error) {
        if (
          attempt ||
          !(error instanceof Error) ||
          !error.message.includes('MAX_CAPTURE_VISIBLE_TAB_CALLS_PER_SECOND')
        )
          throw error
        await new Promise((resolve) => setTimeout(resolve, 1050))
      }
    }
  })
  captureQueue = work.then(
    () => {},
    () => {},
  )
  return work
}

async function forward(m: Pick, s: chrome.runtime.MessageSender) {
  const tab = s.tab
  if (
    s.id !== chrome.runtime.id ||
    !tab?.id ||
    !s.documentId ||
    s.frameId !== 0 ||
    s.url !== m.url ||
    !/^https?:\/\//i.test(m.url)
  )
    throw Error('변경된 페이지입니다. 다시 선택해 주세요.')
  const { x, y, width, height, w, h } = m.viewport
  if (x < 0 || y < 0 || x + width > w || y + height > h || width * height > 6000000)
    throw Error('화면에 보이는 부분을 드래그하세요.')
  // The original tab must remain the visible document on both sides of capture.
  const ownsPage = async (): Promise<CaptureCheck> => {
    const [current] = await chrome.tabs.query({ active: true, windowId: tab.windowId })
    if (current?.id !== tab.id || current?.url !== m.url) return 'tab'
    const [r] = await chrome.scripting.executeScript({
      target: { tabId: tab.id!, documentIds: [s.documentId!] },
      func: () =>
        [
          location.href,
          innerWidth,
          innerHeight,
          scrollX,
          scrollY,
          document.visibilityState,
          (globalThis as typeof globalThis & { checkLens?: () => boolean }).checkLens?.() === true,
        ] as const,
    })
    const view = r?.result
    if (!view || view[0] !== m.url || view[5] !== 'visible') return 'tab'
    if (
      view[1] !== w ||
      view[2] !== h ||
      view[3] + x !== m.result.reading.clip.x ||
      view[4] + y !== m.result.reading.clip.y
    )
      return 'scroll'
    return view[6] ? 'ok' : 'changed'
  }
  const screenshot = await capture(tab.windowId, ownsPage)
  const afterState = await ownsPage()
  if (afterState !== 'ok') throw Error(captureErrors[afterState])
  const source = await createImageBitmap(await (await fetch(screenshot)).blob())
  const kx = source.width / w,
    ky = source.height / h
  const scale = Math.min(1, 2048 / (kx * width), 2048 / (ky * height))
  const out = new OffscreenCanvas(Math.ceil(width * kx * scale), Math.ceil(height * ky * scale))
  out
    .getContext('2d')!
    .drawImage(source, x * kx, y * ky, width * kx, height * ky, 0, 0, out.width, out.height)
  source.close()
  const blob = await out.convertToBlob({ type: 'image/png' })
  if (blob.size > 6 * 1024 * 1024) throw Error('선택한 영역이 너무 큽니다. 조금 줄여 주세요.')
  let response
  try {
    response = await chrome.runtime.sendNativeMessage('io.github.lens.widgets', {
      version: 2,
      autoEligible: m.result.anchor.autoEligible === true,
      url: m.url,
      anchor: m.result.anchor,
      reading: m.result.reading,
      image: await encode(blob),
    })
  } catch {
    throw Error('이 PC에 lens를 설치하고 확장 연결을 확인하세요.')
  }
  if (!response?.ok) throw Error('앱에서 조각을 받지 못했습니다.')
  return '앱에서 미리보기를 확인하세요.'
}
chrome.runtime.onMessage.addListener((m, s, respond) => {
  if (m?.op !== 'pick') return false
  forward(m, s).then(
    (message) => respond({ message }),
    (e) => respond({ message: e instanceof Error ? e.message : '다시 선택해 주세요.' }),
  )
  return true
})
