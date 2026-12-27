import { picker, stillSelected } from './picker'

const local = globalThis as typeof globalThis & { cancelLens?: () => void; checkLens?: () => boolean }
local.cancelLens?.()
local.cancelLens = picker.cancel
local.checkLens = stillSelected
picker.begin(async (result) => {
  if ('error' in result) return
  const { x, y, width, height } = result.reading.clip
  const viewport = { x: x - scrollX, y: y - scrollY, width, height, w: innerWidth, h: innerHeight }
  let status: string
  try {
    const reply = await chrome.runtime.sendMessage({ op: 'pick', result, viewport, url: location.href })
    status = reply?.message || '앱을 열 수 없습니다. 설치 상태를 확인하세요.'
  } catch {
    status = '전송에 실패했습니다. 페이지를 다시 열고 시도해 주세요.'
  }
  const note = document.createElement('div')
  note.setAttribute('role', 'status')
  note.style.cssText =
    'position:fixed;top:20px;left:50%;transform:translateX(-50%);z-index:2147483647;color:white;background:#14243a;padding:12px 20px;border-radius:12px;font:14px system-ui'
  note.textContent = 'lens  ·  ' + status
  document.documentElement.appendChild(note)
  setTimeout(() => note.remove(), 3400)
})
