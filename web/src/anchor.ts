export type Kind = 'value' | 'list' | 'area'
export type Rect = {x: number; y: number; width: number; height: number}
export type Anchor = {
  v: 1; tag: string; path: string; attrs: Record<string, string>
  label: string; title: string; rowKey: string; column: string; headers: string[]
  parentId: string; kind: Kind; region: number[] | null; viewport: number[]
}
export type Reading = {
  clip: Rect; text: string; headers: string[]; rows: string[][]; kind: Kind; caption: string
}
export type Result = {error: string} | {reading: Reading; anchor: Anchor}
const blocks = 'article,section,figure,aside,li,tr,main,form,fieldset,[role=region],[role=listitem]'
const priorities = ['id', 'data-testid', 'data-id', 'data-key', 'itemprop', 'aria-label', 'name']
const forbidden = 'input,textarea,select,[contenteditable=true],iframe,object,embed,video,audio,[data-lens-menu]'
const norm = (s: string | null | undefined) => s?.replace(/\s+/g, ' ').trim().slice(0, 250) || ''
const words = (el: Element | null | undefined) =>
  el ? norm((el as HTMLElement).innerText ?? el.textContent) : ''
const tags = (el: Element) => el.localName.toLowerCase()
export function visible(el: Element) {
  const r = el.getBoundingClientRect()
  const css = getComputedStyle(el)
  return r.width >= 2 && r.height >= 2 && css.visibility === 'visible' &&
    css.display !== 'none' && css.opacity !== '0' && !el.closest('[hidden],[aria-hidden=true]')
}
export function eligible(el: Element | null): el is Element {
  return !!el && !el.closest(forbidden) && el !== document.documentElement && visible(el)
}
function stableValue(s: string | null) {
  if (!s || s.length > 100 || /[0-9a-f]{14,}|^:r\d+:$|[0-9]{9,}/i.test(s)) return ''
  return s
}
function cssPath(el: Element) {
  const parts: string[] = []
  for (let p: Element | null = el; p && p !== document.body && parts.length < 10; p = p.parentElement) {
    const tag = tags(p)
    const id = stableValue(p.id)
    if (id) { parts.unshift(tag + '#' + CSS.escape(id)); break }
    let index = 1
    for (let prev = p.previousElementSibling; prev; prev = prev.previousElementSibling)
      if (tags(prev) === tag) index++
    parts.unshift(tag + ':nth-of-type(' + index + ')')
  }
  return parts.join('>') || 'body'
}
function contextTitle(el: Element) {
  const block = el.closest(blocks) || el.parentElement
  const head = block?.querySelector('caption,legend,figcaption,h1,h2,h3,h4,h5,h6,[role=heading]')
  if (head && head !== el && !head.contains(el) && !el.contains(head)) return words(head)
  if (block?.matches('table,ul,ol') || el.matches('table,ol,ul')) {
    const nearby = (el.closest('table,ul,ol') || block)?.previousElementSibling
    if (nearby?.matches('h1,h2,h3,h4,h5,h6,[role=heading]')) return words(nearby)
  }
  return ''
}
function label(el: Element) {
  const prev = el.previousElementSibling
  if (prev && prev.matches('label,dt,strong,b,span,small,h1,h2,h3,h4,h5,h6') &&
      !/\d/.test(words(prev)) && words(prev).length <= 64) return words(prev)
  return ''
}
function tableData(el: Element) {
  const table = el.closest('table')
  if (!table) return {rowKey:'', column:'', headers:[]}
  const heading = table.tHead?.rows[table.tHead.rows.length - 1] ||
      (table.rows[0]?.querySelector('th') ? table.rows[0] : null)
  const headers = heading ? Array.from(heading.cells).slice(0, 30).map(words) : []
  const cell = el.closest('td,th') as HTMLTableCellElement | null
  const row = el.closest('tr')
  const key = row && row !== heading ? row.querySelector('th[scope="row"]') || row.cells[0] : null
  return {
    rowKey: words(key),
    column: cell ? headers[cell.cellIndex] || '' : '',
    headers: el.matches('table,thead,tbody') ? headers : []
  }
}
function kindOf(el: Element, region: boolean): Kind {
  if (region || el.matches('svg,canvas,img,picture') || el.querySelector('svg,canvas')) return 'area'
  if (el.matches('table,tbody,thead,tr,ol,ul,[role=list]')) return 'list'
  if (!words(el)) return 'area'
  return 'value'
}
function ancestorId(el: Element) {
  return stableValue(el.parentElement?.closest('[id]')?.id ?? '')
}
export function describe(el: Element, rect?: Rect): Anchor {
  const r = el.getBoundingClientRect()
  const attrs: Record<string,string> = {}
  for (const k of priorities) {
    const v = stableValue(el.getAttribute(k))
    if (v) attrs[k] = v
  }
  return {
    v:1, tag:tags(el), path:cssPath(el), attrs, label:label(el), title:contextTitle(el),
    parentId:ancestorId(el), kind:kindOf(el, !!rect), ...tableData(el),
    region:rect ? [(rect.x-r.x)/r.width, (rect.y-r.y)/r.height, rect.width/r.width, rect.height/r.height] : null,
    viewport:[innerWidth,innerHeight]
  }
}

// A path is a hint. It may become the next product or a different row after a reorder.
export function locate(a: Anchor): Element | null {
  if (a.v !== 1 || !/^[a-z][a-z0-9-]{0,59}$/.test(a.tag) ||
      !['area','value','list'].includes(a.kind)) return null
  const all = document.getElementsByTagName(a.tag)
  if (all.length > 15000) return null
  const choices: {el:Element; score:number}[] = []
  const exactKeys = priorities.filter(k => Object.hasOwn(a.attrs, k))
  for (const el of all) {
    if (exactKeys.some(k => el.getAttribute(k) !== a.attrs[k])) continue
    if (a.parentId && a.parentId !== ancestorId(el)) continue
    if (a.rowKey || a.column || a.headers.length) {
      const ctx = tableData(el)
      if (a.rowKey && ctx.rowKey !== a.rowKey) continue
      if (a.column && ctx.column !== a.column) continue
      if (a.headers.length && !a.headers.every(h => ctx.headers.includes(h))) continue
    }
    if (a.label && a.label !== label(el)) continue
    if (a.title && a.title !== contextTitle(el)) continue
    if (!eligible(el) || kindOf(el, !!a.region) !== a.kind) continue
    const key = exactKeys.length || a.rowKey || a.column || a.headers.length ||
                a.title || a.label || a.parentId
    if (!key && all.length !== 1) continue
    let score = 0
    if (a.rowKey && a.column) score += 12
    if (exactKeys.length) score += 9
    if (a.label || a.title) score += 6
    if (a.parentId || a.headers.length || a.rowKey) score += 4
    if (a.path === cssPath(el)) score += 1
    choices.push({el,score})
    if (choices.length > 32) return null
  }
  choices.sort((x,y) => y.score - x.score)
  if (choices.length !== 1 && (!choices.length || choices[0].score - choices[1].score < 3)) return null
  return choices[0].el
}

export function regionRect(el: Element, a: Anchor): Rect {
  const r = el.getBoundingClientRect()
  const [left,top,width,height] = a.region || [0,0,1,1]
  return {x:r.x + left*r.width,y:r.y + top*r.height,width:r.width*width,height:r.height*height}
}
function list(el: Element): string[][] {
  if (el.matches('ul,ol,[role=list]')) return Array.from(el.children).filter(visible).slice(0,100).map(x=>[words(x)])
  const rows = el instanceof HTMLTableRowElement ? [el] :
    Array.from(el.querySelectorAll(':scope > tbody > tr,:scope > tr'))
  const values: string[][] = []
  for (const row of rows) {
    if (values.length === 100) break
    if (!visible(row) || row.closest('thead') || (!row.querySelector('td') && !el.matches('tr'))) continue
    values.push(Array.from(row.querySelectorAll(':scope > td,:scope > th')).slice(0,30).map(words))
  }
  return values
}
export function read(el: Element, a: Anchor): Result {
  if (!eligible(el)) return {error:'missing'}
  const r = regionRect(el,a)
  if (r.width < 2 || r.height < 2 || r.width > 4096 || r.height > 4096 ||
      r.width * r.height > 6000000) return {error:'size'}
  const sensitive = [el, ...el.querySelectorAll(forbidden)]
  if (sensitive.some(x=>{
    if (!x.matches(forbidden) || !visible(x)) return false
    const b = x.getBoundingClientRect()
    return b.right > r.x && b.left < r.x+r.width && b.bottom > r.y && b.top < r.y+r.height
  })) return {error:'private'}
  const clip = { x:Math.round(r.x + scrollX), y:Math.round(r.y+scrollY),
    width:Math.round(r.width),height:Math.round(r.height) }
  const rows = a.kind === 'list' ? list(el) : []
  const text = a.kind === 'value' ? norm((el as HTMLElement).innerText ?? el.textContent) : ''
  const headers = tableData(el).headers
  return { anchor:a, reading:{clip,kind:a.kind,text,headers,rows,
    caption:[...new Set([a.title,a.rowKey,a.column || a.label].filter(Boolean))].join(' · ').slice(0,120) ||
      norm(el.getAttribute('aria-label')) || norm(document.title) || location.hostname} }
}
