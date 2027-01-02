import {
  Anchor,
  Result,
  Rect,
  eligible,
  describe,
  read,
  visible,
  locate,
  regionRect,
  inspect,
  hasPasswordField,
  deepElementFromPoint,
  composedParent,
  extractCandidates,
  fingerprint,
} from './anchor'

type Close = (r: Result | { error: string }) => void
let stop: (() => void) | null = null
let finished: Result | null = null
let generation = 0
let latest: (() => boolean) | null = null

export function stillSelected() {
  return latest?.() ?? false
}
const msg: Record<string, string> = {
  private: '입력란·동영상·외부 프레임은 제외하고 선택하세요.',
  covered: '위에 겹친 창을 닫은 뒤 선택하세요.',
  size: '영역을 줄이거나 작은 요소를 골라 주세요.',
  missing: '대상을 다시 골라 주세요.',
}
function createNode<K extends keyof HTMLElementTagNameMap>(tag: K, parent: Node, text?: string) {
  const n = document.createElement(tag)
  if (text) n.textContent = text
  parent.appendChild(n)
  return n
}
function target(x: number, y: number) {
  const e = deepElementFromPoint(x, y)
  if (!eligible(e)) return null
  return e.closest('svg') ?? e
}
const clamp = (v: number, max: number) => Math.max(0, Math.min(v, max))
function relativeTo(el: Element, r: Rect) {
  let node = el
  while (composedParent(node) && node !== document.body) {
    const b = node.getBoundingClientRect()
    if (b.left <= r.x && b.right >= r.x + r.width && b.top <= r.y && b.bottom >= r.y + r.height) break
    node = composedParent(node)!
  }
  return node
}

function selection(pick: Element, area?: Rect) {
  const el = area ? relativeTo(pick, area) : pick
  const anchor = describe(el, area)
  if (!area || (el !== document.body && locate(anchor) === el)) return { el, anchor }
  // A page-sized container moves the crop as ads change the document height.
  // Follow a real element at the pointer or inside the crop instead.
  const candidates = [
    pick,
    target(area.x + area.width / 2, area.y + area.height / 2),
    target(area.x + area.width - 2, area.y + area.height - 2),
  ]
  for (const item of candidates) {
    if (!item || item === document.body || !eligible(item)) continue
    const r = item.getBoundingClientRect()
    if (
      r.right <= area.x ||
      r.bottom <= area.y ||
      r.left >= area.x + area.width ||
      r.top >= area.y + area.height
    )
      continue
    const alternative: Anchor = {
      ...describe(item),
      kind: 'area',
      numeric: false,
      offset: [area.x - r.x, area.y - r.y, area.width, area.height, r.width, r.height],
    }
    if (locate(alternative) === item) return { el: item, anchor: alternative }
  }
  return { el, anchor }
}

export function begin(done?: Close) {
  stop?.()
  const current = ++generation
  finished = null
  latest = null
  const host = createNode('div', document.documentElement)
  host.setAttribute('data-lens-menu', '')
  host.style.cssText =
    'all:initial!important;display:block!important;position:fixed!important;top:0!important;left:0!important;width:0!important;height:0!important;z-index:2147483647!important;pointer-events:none!important;'
  const shadow = host.attachShadow({ mode: 'closed' })
  createNode('style', shadow, styles)
  const outline = createNode('div', shadow)
  outline.className = 'box'
  const bar = createNode('div', shadow)
  bar.className = 'bar'
  createNode('strong', bar, '◉  lens')
  const kindPill = createNode('em', bar, '')
  kindPill.className = 'pill'
  kindPill.hidden = true
  const autoPill = createNode('em', bar, '')
  autoPill.className = 'pill'
  autoPill.hidden = true
  const trail = createNode('div', bar)
  trail.className = 'trail'
  trail.hidden = true
  const label = createNode('span', bar, '클릭해 선택 · 드래그해 자르기')
  const act = (name: string, tip: string, run: () => void) => {
    const b = createNode('button', bar, name)
    b.title = tip
    b.setAttribute('aria-label', tip)
    b.addEventListener('click', (e) => {
      if (!e.isTrusted) return
      e.preventDefault()
      e.stopPropagation()
      run()
    })
    return b
  }
  let hover: Element | null = null
  let pick: Element | null = null
  let branch: Element[] = []
  let area: Rect | undefined
  let down: { x: number; y: number; el: Element } | null = null
  const events = new AbortController()
  function finish(result: Result) {
    if (events.signal.aborted) return
    events.abort()
    host.remove()
    stop = null
    requestAnimationFrame(() =>
      requestAnimationFrame(() => {
        if (generation !== current) return
        finished = result
        done?.(result)
      }),
    )
  }
  function select(el: Element | null, custom?: Rect) {
    pick = el
    area = custom
    if (!pick) {
      branch = []
      hover = null
    }
    draw()
  }
  function resize(up: boolean) {
    if (!pick) return
    const upParent = composedParent(pick)
    if (up && eligible(upParent) && upParent !== document.body) {
      branch.push(pick)
      select(upParent)
    } else if (!up) {
      const e =
        branch.pop() ||
        Array.from(pick.children).find(eligible) ||
        (pick.shadowRoot ? Array.from(pick.shadowRoot.children).find(eligible) : undefined)
      if (e) select(e)
    }
  }
  const larger = act('＋', '상위 요소 선택 (+)', () => resize(true))
  const smaller = act('−', '하위 요소 선택 (-)', () => resize(false))
  const reset = act('다시', '다시 선택', () => select(null))
  function accept() {
    if (!pick) return
    const { el, anchor } = selection(pick, area)
    anchor.autoEligible = locate(anchor) === el
    const data = read(el, anchor)
    if ('error' in data) {
      label.textContent = msg[data.error] ?? msg.missing ?? ''
      return
    }
    const url = location.href
    latest = () => {
      if (location.href !== url || !el.isConnected) return false
      if (data.anchor.autoEligible && locate(data.anchor) !== el) return false
      const next = read(el, data.anchor)
      return 'reading' in next && JSON.stringify(next.reading) === JSON.stringify(data.reading)
    }
    finish(data)
  }
  const save = act('미리보기', '미리보기 (Enter)', accept)
  save.className = 'ok'
  act('×', '닫기 (Esc)', () => finish({ error: 'cancelled' }))
  function draw() {
    const el = pick || hover
    const r = area ?? el?.getBoundingClientRect()
    outline.hidden = !r
    for (const b of [larger, smaller, save, reset]) b.hidden = !pick
    trail.hidden = !pick || !!area
    if (el && r) {
      const resolved = area ? selection(el, area) : null
      const info = resolved
        ? { kind: 'area' as const, summary: '영역', auto: locate(resolved.anchor) === resolved.el }
        : inspect(el, area)
      kindPill.textContent = info.summary
      kindPill.hidden = false
      autoPill.textContent = info.auto ? '자동 갱신 가능' : '고유 단서 부족 · ＋ 권장'
      autoPill.className = 'pill ' + (info.auto ? 'auto' : 'warn')
      autoPill.hidden = false
      if (pick && !area) {
        trail.textContent = ''
        const chain: Element[] = []
        for (
          let p: Element | null = pick;
          p && p !== document.body && chain.length < 3;
          p = composedParent(p)
        )
          if (eligible(p)) chain.unshift(p)
        for (const [idx, node] of chain.entries()) {
          if (idx > 0) createNode('i', trail, '›')
          const crumb = createNode('button', trail, node.localName.toLowerCase())
          crumb.className = 'crumb' + (node === pick ? ' active' : '')
          crumb.title = '이 요소로 이동'
          crumb.addEventListener('click', (e) => {
            if (!e.isTrusted) return
            e.preventDefault()
            e.stopPropagation()
            if (node !== pick) select(node)
          })
        }
      }
      Object.assign(outline.style, {
        left: r.x + 'px',
        top: r.y + 'px',
        width: r.width + 'px',
        height: r.height + 'px',
      })
      label.textContent =
        Math.round(r.width) +
        ' × ' +
        Math.round(r.height) +
        (pick ? '  ·  방향키 이동 / Shift 크기' : '  ·  클릭 또는 드래그')
      bar.classList.toggle('below', r.y < 74 && r.y + r.height < innerHeight - 80)
    } else {
      kindPill.hidden = true
      autoPill.hidden = true
      label.textContent = '클릭해 선택 · 드래그해 자르기'
    }
  }
  function watch<K extends keyof DocumentEventMap>(key: K, handler: (e: DocumentEventMap[K]) => void) {
    document.addEventListener(
      key,
      (e) => {
        if (!e.isTrusted || e.composedPath().includes(host)) return
        handler(e)
      },
      { capture: true, signal: events.signal },
    )
  }
  function block(e: Event) {
    e.preventDefault()
    e.stopImmediatePropagation()
  }
  for (const event of ['click', 'auxclick', 'dblclick', 'mousedown', 'mouseup', 'dragstart'] as const)
    watch(event, block)
  watch('pointerdown', (e) => {
    block(e)
    const el = target(e.clientX, e.clientY)
    if (e.button === 0 && el) {
      down = { x: e.clientX, y: e.clientY, el }
      area = undefined
      pick = null
      branch = []
    }
  })
  function crop(x: number, y: number): Rect | undefined {
    if (!down || Math.abs(x - down.x) < 5 || Math.abs(y - down.y) < 5) return
    return {
      x: Math.min(x, down.x),
      y: Math.min(y, down.y),
      width: Math.abs(x - down.x),
      height: Math.abs(y - down.y),
    }
  }
  watch('pointermove', (e) => {
    if (pick) return
    hover = target(e.clientX, e.clientY)
    if (down) area = crop(e.clientX, e.clientY)
    draw()
  })
  watch('pointerup', (e) => {
    block(e)
    if (!down) return
    const r = crop(clamp(e.clientX, innerWidth), clamp(e.clientY, innerHeight))
    const point = down
    down = null
    select(point.el, r)
  })
  watch('scroll', () => {
    if (area) select(null)
    else draw()
  })
  watch('keydown', (e) => {
    block(e)
    if (e.key === 'Escape') return finish({ error: 'cancelled' })
    if (e.key === 'Enter') return accept()
    if (e.key === '+' || e.key === '=') return resize(true)
    if (e.key === '-') return resize(false)
    if (!pick || !e.key.startsWith('Arrow')) return
    const { x, y, width, height } = area || pick.getBoundingClientRect()
    const dx = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0
    const dy = e.key === 'ArrowDown' ? 1 : e.key === 'ArrowUp' ? -1 : 0
    if (e.shiftKey)
      area = {
        x,
        y,
        width: Math.max(5, clamp(width + dx, innerWidth - x)),
        height: Math.max(5, clamp(height + dy, innerHeight - y)),
      }
    else
      area = { x: clamp(x + dx, innerWidth - width), y: clamp(y + dy, innerHeight - height), width, height }
    draw()
  })
  stop = () => finish({ error: 'cancelled' })
  draw()
  return true
}

function resolve(a: Anchor, focus = false, detailed = false, checkAuth = false): Result {
  if (checkAuth && hasPasswordField()) return { error: 'auth' }
  const status = { error: 'missing' }
  const el = locate(a, detailed ? status : undefined)
  if (!el) return status
  const r = regionRect(el, a)
  if (r.y < 0 || r.y + r.height > innerHeight || r.x < 0 || r.x + r.width > innerWidth || focus)
    el.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' })
  if (!visible(el)) return { error: 'missing' }
  if (focus)
    el.animate([{ outline: '4px solid #08bda3' }, { outline: '4px solid transparent' }], { duration: 2100 })
  return read(el, a)
}
function take() {
  const r = finished
  finished = null
  if (r && 'reading' in r && !stillSelected()) return { error: 'changed' }
  return r
}
export const picker = { begin, take, resolve, extractCandidates, fingerprint, cancel: () => stop?.() }
const styles = [
  '*{box-sizing:border-box} [hidden]{display:none!important}',
  '.box{position:fixed;outline:2px solid #00d2b0;box-shadow:0 0 0 99999px #0716236e,0 0 0 4px #00d2b038;background:#0cfacd1f;border-radius:4px;pointer-events:none;transition:left 60ms ease-out,top 60ms ease-out,width 60ms ease-out,height 60ms ease-out}',
  '.bar{pointer-events:auto;position:fixed;left:50%;transform:translateX(-50%);top:16px;display:flex;align-items:center;gap:6px;max-width:97vw;padding:7px 10px 7px 14px;background:#101d31eb;backdrop-filter:blur(12px);color:#f7fafd;font:13px/20px "Segoe UI Variable Text",system-ui,sans-serif;border:1px solid #4d647e;border-radius:14px;box-shadow:0 8px 28px #07111e88;white-space:nowrap}',
  '.bar.below{bottom:16px;top:auto}strong{font-size:16px;color:#66ebd2;margin-right:8px;letter-spacing:-0.02em}span{margin-right:5px;overflow:hidden;text-overflow:ellipsis}',
  '.pill{font-style:normal;font-size:11px;font-weight:700;padding:2px 8px;border-radius:999px;background:#23354f;color:#d8e6f6}',
  '.pill.auto{background:#12443c;color:#71f0d3}.pill.warn{background:#4d3014;color:#ffcb88}',
  '.trail{display:flex;align-items:center;gap:2px;margin:0 4px}.trail i{font-style:normal;color:#7f96b0;font-size:11px}',
  '.crumb{padding:3px 6px;font-size:11px;background:transparent;color:#a8bed6;border-radius:5px}.crumb.active{background:#29405e;color:#fff}',
  'button{border:0;border-radius:8px;padding:7px 10px;background:#263852;color:#f5f9fc;cursor:pointer;font:600 13px "Segoe UI Variable Text",system-ui;transition:background 110ms ease}button:hover{background:#384f70}.ok{background:#42dfc1;color:#082630}.ok:hover{background:#66f2d6}',
].join('')
