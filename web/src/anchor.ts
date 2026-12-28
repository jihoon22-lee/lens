export type Kind = 'value' | 'list' | 'area'
export type Rect = { x: number; y: number; width: number; height: number }
export type Anchor = {
  v: 1
  autoEligible?: boolean
  tag: string
  path: string
  attrs: Record<string, string>
  label: string
  title: string
  rowKey: string
  column: string
  headers: string[]
  parentId: string
  kind: Kind
  region: number[] | null
  viewport: number[]
  keyColumn?: string
  scope?: string
  classes?: string[]
  numeric?: boolean
  shadowHosts?: string[]
  // Pixel offsets from a uniquely identifiable element when a crop spans siblings.
  offset?: number[] | null
}
export type Reading = {
  clip: Rect
  text: string
  headers: string[]
  rows: string[][]
  kind: Kind
  caption: string
}
export type Result = { error: string } | { reading: Reading; anchor: Anchor }
const blocks = 'article,section,figure,aside,li,tr,main,form,fieldset,[role=region],[role=listitem]'
const priorities = ['id', 'data-testid', 'data-id', 'data-key', 'itemprop', 'aria-label', 'name']
const forbidden =
  'input,textarea,select,[contenteditable]:not([contenteditable=false]),iframe,object,embed,video,audio,[data-lens-menu]'
const norm = (s: string | null | undefined) => s?.replace(/\s+/g, ' ').trim().slice(0, 250) || ''
const words = (el: Element | null | undefined) =>
  el ? norm((el as HTMLElement).innerText ?? el.textContent) : ''
const tags = (el: Element) => el.localName.toLowerCase()
const MAX_SHADOW_DEPTH = 6
const MAX_DOM_SCAN = 15000

function parentOf(el: Element): Element | null {
  if (el.parentElement) return el.parentElement
  const root = el.getRootNode()
  return root instanceof ShadowRoot ? root.host : null
}
export function composedParent(el: Element): Element | null {
  return parentOf(el)
}
function composedContains(ancestor: Element, node: Element): boolean {
  for (let cur: Element | null = node; cur; cur = parentOf(cur)) {
    if (cur === ancestor) return true
  }
  return false
}
export function deepElementFromPoint(x: number, y: number): Element | null {
  let node: Element | null = document.elementFromPoint(x, y)
  let depth = 0
  while (node && node.shadowRoot && depth < MAX_SHADOW_DEPTH) {
    const inner = node.shadowRoot.elementFromPoint(x, y)
    if (!inner || inner === node) break
    node = inner
    depth++
  }
  return node
}
function inMatchingAncestor(el: Element, selector: string): boolean {
  for (let cur: Element | null = el; cur; cur = parentOf(cur)) {
    if (cur.matches(selector)) return true
  }
  return false
}
function shadowHostChain(el: Element): string[] {
  const chain: string[] = []
  let root = el.getRootNode()
  while (root instanceof ShadowRoot && chain.length < MAX_SHADOW_DEPTH) {
    const host = root.host
    let key = tags(host)
    for (const attr of ['id', 'data-testid', 'data-id', 'data-key', 'aria-label']) {
      const val = stableValue(host.getAttribute(attr))
      if (val) {
        key += '[' + attr + '=' + val + ']'
        break
      }
    }
    chain.unshift(key)
    root = host.getRootNode()
  }
  return chain
}
function deepElementsByTag(tag: string): Element[] | null {
  const found: Element[] = []
  let scanned = 0
  function visit(root: Document | ShadowRoot, depth: number): boolean {
    const nodes = root.querySelectorAll('*')
    for (const el of nodes) {
      if (++scanned > MAX_DOM_SCAN) return false
      if (tags(el) === tag) found.push(el)
      if (el.shadowRoot && depth < MAX_SHADOW_DEPTH) {
        if (!visit(el.shadowRoot, depth + 1)) return false
      }
    }
    return true
  }
  return visit(document, 0) ? found : null
}
function painted(el: Element) {
  const r = el.getBoundingClientRect()
  const css = getComputedStyle(el)
  return (
    r.width >= 2 &&
    r.height >= 2 &&
    css.visibility === 'visible' &&
    css.display !== 'none' &&
    css.opacity !== '0'
  )
}
export function visible(el: Element) {
  return painted(el) && !inMatchingAncestor(el, '[hidden],[aria-hidden=true]')
}
export function hasPasswordField() {
  const checkRoot = (root: Document | ShadowRoot, depth: number): boolean => {
    for (const el of root.querySelectorAll('input[type=password]')) {
      if (el.getClientRects().length === 0 || !visible(el)) continue
      const r = el.getBoundingClientRect()
      if (r.right <= 0 || r.bottom <= 0 || r.left >= innerWidth || r.top >= innerHeight) continue
      let hiddenAncestor = false
      for (let p: Element | null = parentOf(el); p && p !== document.documentElement; p = parentOf(p)) {
        const css = getComputedStyle(p)
        if (css.opacity === '0' || css.visibility === 'hidden' || css.display === 'none') {
          hiddenAncestor = true
          break
        }
      }
      if (!hiddenAncestor) return true
    }
    if (depth < 3) {
      for (const el of root.querySelectorAll('*')) {
        if (el.shadowRoot && checkRoot(el.shadowRoot, depth + 1)) return true
      }
    }
    return false
  }
  return checkRoot(document, 0)
}
export function eligible(el: Element | null): el is Element {
  return !!el && !inMatchingAncestor(el, forbidden) && el !== document.documentElement && visible(el)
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
    if (id) {
      parts.unshift(tag + '#' + CSS.escape(id))
      break
    }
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
  const ref = el.getAttribute('aria-labelledby')
  if (ref) {
    const root = el.getRootNode()
    const byId = (id: string) =>
      root instanceof ShadowRoot ? root.getElementById(id) : document.getElementById(id)
    const text = ref
      .split(/\s+/)
      .map(byId)
      .filter((node) => node && node !== el && !node.contains(el))
      .map(words)
      .join(' ')
    if (text) return norm(text)
  }
  const prev = el.previousElementSibling
  if (
    prev &&
    prev.matches('label,dt,strong,b,span,small,h1,h2,h3,h4,h5,h6') &&
    !/\d/.test(words(prev)) &&
    words(prev).length <= 64
  )
    return words(prev)
  return ''
}
type TableMeta = {
  heading: Element | null
  headers: string[]
  ambiguous: boolean
}
const ariaTableSel = '[role="table"],[role="grid"],[role="treegrid"]'
const ariaRowSel = '[role="row"]'
const ariaCellSel = '[role="cell"],[role="gridcell"],[role="rowheader"],[role="columnheader"]'

function tableMeta(table: Element, cache?: WeakMap<Element, TableMeta>): TableMeta {
  const cached = cache?.get(table)
  if (cached) return cached
  let heading: Element | null = null
  let headers: string[] = []
  let ambiguous = false
  if (table instanceof HTMLTableElement) {
    heading =
      table.tHead?.rows[table.tHead.rows.length - 1] ||
      (table.rows[0]?.matches(':has(> th:not([scope=row])):not(:has(> td))') ? table.rows[0] : null)
    headers = heading
      ? Array.from((heading as HTMLTableRowElement).cells)
          .slice(0, 30)
          .map(words)
      : []
    ambiguous =
      headers.length > 0 &&
      (new Set(headers).size !== headers.length ||
        headers.some((x) => !x) ||
        !!heading?.querySelector('[colspan]:not([colspan="1"])'))
  } else {
    const rows = Array.from(table.querySelectorAll(ariaRowSel)).filter(
      (r) => r.closest(ariaTableSel) === table,
    )
    heading =
      rows.find(
        (r) =>
          !!r.querySelector('[role="columnheader"]') && !r.querySelector('[role="cell"],[role="gridcell"]'),
      ) || null
    const cols = heading
      ? Array.from(heading.querySelectorAll('[role="columnheader"]')).filter(
          (c) => c.closest(ariaRowSel) === heading,
        )
      : []
    headers = cols.slice(0, 30).map(words)
    ambiguous =
      headers.length > 0 &&
      (new Set(headers).size !== headers.length ||
        headers.some((x) => !x) ||
        cols.some((c) => {
          const span = c.getAttribute('aria-colspan')
          return !!span && span !== '1'
        }))
  }
  const meta: TableMeta = { heading, headers, ambiguous }
  cache?.set(table, meta)
  return meta
}
function tableData(el: Element, expected?: Anchor, cache?: WeakMap<Element, TableMeta>) {
  const table = el.closest('table,' + ariaTableSel)
  if (!table) return { rowKey: '', keyColumn: '', column: '', headers: [] as string[], ambiguous: false }
  const { heading, headers, ambiguous } = tableMeta(table, cache)
  if (table instanceof HTMLTableElement) {
    const cell = el.closest('td,th') as HTMLTableCellElement | null
    const row = el.closest('tr')
    const key =
      row && row !== heading
        ? expected?.keyColumn
          ? row.cells[headers.indexOf(expected.keyColumn)]
          : row.querySelector<HTMLTableCellElement>(':scope > th[scope="row"]') || row.cells[0]
        : null
    return {
      rowKey: words(key),
      keyColumn: key ? headers[key.cellIndex] || '' : '',
      column: cell ? headers[cell.cellIndex] || '' : '',
      headers: el.matches('table,thead,tbody,tr') ? headers : [],
      ambiguous,
    }
  }
  const cell = el.closest(ariaCellSel)
  const row = el.closest(ariaRowSel)
  const rowCells =
    row && row.closest(ariaTableSel) === table
      ? Array.from(row.querySelectorAll(ariaCellSel)).filter((c) => c.closest(ariaRowSel) === row)
      : []
  const keyIndex =
    row && row !== heading
      ? expected?.keyColumn
        ? headers.indexOf(expected.keyColumn)
        : Math.max(
            0,
            rowCells.findIndex((c) => c.getAttribute('role') === 'rowheader'),
          )
      : -1
  const keyCell = keyIndex >= 0 ? rowCells[keyIndex] : null
  const cellIndex = cell ? rowCells.indexOf(cell) : -1
  return {
    rowKey: words(keyCell),
    keyColumn: keyIndex >= 0 ? headers[keyIndex] || '' : '',
    column: cellIndex >= 0 ? headers[cellIndex] || '' : '',
    headers: el.matches(ariaTableSel + ',' + ariaRowSel) ? headers : [],
    ambiguous,
  }
}
function kindOf(el: Element, region: boolean): Kind {
  if (region || el.matches('svg,canvas,img,picture')) return 'area'
  if (el.matches('table,tbody,thead,tr,ol,ul,dl,[role=list],' + ariaTableSel + ',' + ariaRowSel))
    return 'list'
  if (!words(el) || el.querySelector('svg,canvas')) return 'area'
  return 'value'
}
function ancestorId(el: Element) {
  return stableValue(el.parentElement?.closest('[id]')?.id ?? '')
}
// A repeated component can have an identity on its wrapper, not on its amount.
function componentKey(el: Element) {
  const parent = el.parentElement?.closest('[data-id],[data-key],[data-testid]')
  if (!parent) return ''
  for (const name of ['data-id', 'data-key', 'data-testid']) {
    const value = stableValue(parent.getAttribute(name))
    if (value) return name + '=' + value
  }
  return ''
}
function classHints(el: Element) {
  return Array.from(el.classList)
    .filter(
      (c) =>
        /^[A-Za-z][-_a-zA-Z]{2,60}$/.test(c) &&
        !/^(?:is-|has-|js-|ng-|css-|active$|visible$|hidden$|selected$|red$|green$)/i.test(c),
    )
    .slice(0, 3)
}
function looksNumeric(el: Element) {
  return /^[^\d]*[+−-]?(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d+)?[^\d]*$/.test(words(el))
}
export function describe(el: Element, rect?: Rect): Anchor {
  const r = el.getBoundingClientRect()
  const attrs: Record<string, string> = {}
  for (const k of priorities) {
    const v = stableValue(el.getAttribute(k))
    if (v) attrs[k] = v
  }
  const { rowKey, keyColumn, column, headers } = tableData(el)
  const kind = kindOf(el, !!rect)
  const shadowHosts = shadowHostChain(el)
  return {
    v: 1,
    tag: tags(el),
    path: cssPath(el),
    attrs,
    label: label(el),
    title: contextTitle(el),
    parentId: ancestorId(el),
    scope: componentKey(el),
    classes: classHints(el),
    shadowHosts,
    kind,
    rowKey,
    keyColumn,
    column,
    headers,
    numeric: kind === 'value' && looksNumeric(el),
    region: rect
      ? [(rect.x - r.x) / r.width, (rect.y - r.y) / r.height, rect.width / r.width, rect.height / r.height]
      : null,
    viewport: [innerWidth, innerHeight],
  }
}

// Keep in sync with Anchor.CanRefresh. Structural hints only narrow a match.
// Siblings can share a style or a parent even after the chosen item disappears.
function hasIdentity(a: Anchor) {
  return !!(
    a.title ||
    a.label ||
    a.scope ||
    (a.rowKey && (a.column || a.tag === 'tr')) ||
    (a.kind === 'list' && a.headers.length) ||
    a.tag === 'h1' ||
    a.shadowHosts?.some((h) => h.includes('[')) ||
    ['id', 'data-id', 'data-key', 'data-testid', 'aria-label'].some((k) => a.attrs[k]?.trim())
  )
}
export type Lookup = { error: string }

// A path is a hint. It may become the next product or a different row after a reorder.
export function locate(a: Anchor, status?: Lookup): Element | null {
  if (a.autoEligible === false || !hasIdentity(a)) return null
  if (a.v !== 1 || !/^[a-z][a-z0-9-]{0,59}$/.test(a.tag) || !['area', 'value', 'list'].includes(a.kind))
    return null
  const wantShadow = a.shadowHosts ?? []
  const all = wantShadow.length ? deepElementsByTag(a.tag) : document.getElementsByTagName(a.tag)
  if (!all || all.length > MAX_DOM_SCAN) return null
  let match: Element | null = null
  const exactKeys = priorities.filter((k) => Object.hasOwn(a.attrs, k))
  const identified = exactKeys.length > 0 || !!(a.rowKey && a.column)
  const needClass = !identified && !!a.classes?.length
  const tables = new WeakMap<Element, TableMeta>()
  for (const el of all) {
    if (wantShadow.length) {
      const chain = shadowHostChain(el)
      if (chain.length !== wantShadow.length || chain.some((h, idx) => h !== wantShadow[idx])) continue
    }
    if (exactKeys.some((k) => el.getAttribute(k) !== a.attrs[k])) continue
    if (needClass && !a.classes!.some((c) => el.classList.contains(c))) continue
    if (a.parentId && a.parentId !== ancestorId(el)) continue
    if (a.scope && a.scope !== componentKey(el)) continue
    if (a.rowKey || a.column || a.headers.length) {
      const ctx = tableData(el, a, tables)
      if (
        ctx.ambiguous ||
        (a.keyColumn && a.keyColumn !== ctx.keyColumn) ||
        (a.headers.length && !a.headers.every((h) => ctx.headers.includes(h)))
      ) {
        if (status) status.error = 'schema'
        continue
      }
      if (a.rowKey && ctx.rowKey !== a.rowKey) continue
      if (a.column && ctx.column !== a.column) continue
    }
    if (a.label && a.label !== label(el)) continue
    if (a.title && a.title !== contextTitle(el)) continue
    if (!eligible(el) || kindOf(el, !!a.region || !!a.offset) !== a.kind) continue

    // Decide uniqueness before testing the changing value. A temporary placeholder
    // in one of two cards must never make the other one unique.
    if (match) {
      if (status) status.error = 'ambiguous'
      return null
    }
    match = el
  }
  if (
    match &&
    ((a.numeric && !looksNumeric(match)) ||
      match.closest('[aria-busy=true]') ||
      (a.kind === 'value' && /^(?:loading|불러오는 중|로딩 중)[.… ]*$/i.test(words(match))))
  ) {
    if (status) status.error = 'loading'
    return null
  }
  return match
}

export function regionRect(el: Element, a: Anchor): Rect {
  const r = el.getBoundingClientRect()
  if (a.offset && a.offset.length >= 4) {
    const [x = 0, y = 0, width = 0, height = 0] = a.offset
    return { x: r.left + x, y: r.top + y, width, height }
  }
  const [left = 0, top = 0, width = 1, height = 1] = a.region || [0, 0, 1, 1]
  return {
    x: r.x + left * r.width,
    y: r.y + top * r.height,
    width: r.width * width,
    height: r.height * height,
  }
}
function list(el: Element): string[][] {
  if (el.matches('ul,ol,[role=list]'))
    return Array.from(el.children)
      .filter(visible)
      .slice(0, 100)
      .map((x) => [words(x)])
  if (el.matches('dl')) {
    const pairs: string[][] = []
    let term = ''
    for (const child of Array.from(el.children)) {
      if (!visible(child)) continue
      const tag = tags(child)
      if (tag === 'dt') term = words(child)
      else if (tag === 'dd' && term) {
        pairs.push([term, words(child)])
        if (pairs.length === 100) break
      }
    }
    return pairs
  }
  if (el.matches(ariaTableSel + ',' + ariaRowSel)) {
    const table = el.closest(ariaTableSel) || el
    const rows = el.matches(ariaRowSel)
      ? [el]
      : Array.from(el.querySelectorAll(ariaRowSel)).filter((r) => r.closest(ariaTableSel) === table)
    const values: string[][] = []
    for (const row of rows) {
      if (values.length === 100) break
      if (!visible(row)) continue
      const cells = Array.from(row.querySelectorAll(ariaCellSel)).filter((c) => c.closest(ariaRowSel) === row)
      if (!cells.length || cells.every((c) => c.getAttribute('role') === 'columnheader')) continue
      values.push(cells.slice(0, 30).map(words))
    }
    return values
  }
  const rows =
    el instanceof HTMLTableRowElement
      ? [el]
      : Array.from(el.querySelectorAll(':scope > tbody > tr,:scope > tr'))
  const values: string[][] = []
  for (const row of rows) {
    if (values.length === 100) break
    if (!visible(row) || row.closest('thead') || (!row.querySelector('td') && !el.matches('tr'))) continue
    values.push(Array.from(row.querySelectorAll(':scope > td,:scope > th')).slice(0, 30).map(words))
  }
  return values
}
export function inspect(el: Element, area?: Rect) {
  const anchor = describe(el, area)
  const auto = locate(anchor) === el
  let summary = anchor.kind === 'area' ? '영역' : anchor.numeric ? '수치' : '상태'
  if (anchor.kind === 'list') {
    const rows = list(el)
    const cols = Math.max(anchor.headers.length, rows[0]?.length || 0)
    summary = cols > 1 ? `표 · ${rows.length}×${cols}` : `목록 · ${rows.length}행`
  }
  return { kind: anchor.kind, summary, auto }
}
export function read(el: Element, a: Anchor): Result {
  if (!eligible(el)) return { error: 'missing' }
  if (a.offset) {
    // If a spanning crop has reflowed, a pixel displacement is no longer evidence
    // that the neighboring elements occupy the same area.
    const box = el.getBoundingClientRect()
    const baseW = a.offset[4]
    const baseH = a.offset[5]
    if (
      baseW === undefined ||
      baseH === undefined ||
      Math.abs(baseW - box.width) > 2 ||
      Math.abs(baseH - box.height) > 2
    )
      return { error: 'missing' }
  }
  const r = regionRect(el, a)
  if (r.width < 2 || r.height < 2 || r.width > 4096 || r.height > 4096 || r.width * r.height > 6000000)
    return { error: 'size' }
  // Overlays can be siblings, and aria-hidden does not make a field invisible.
  const root = el.getRootNode()
  const sensitive = Array.from(document.querySelectorAll(forbidden)).concat(
    root instanceof ShadowRoot ? Array.from(root.querySelectorAll(forbidden)) : [],
  )
  if (
    sensitive.some((x) => {
      if (x.hasAttribute('data-lens-menu') || !painted(x)) return false
      const b = x.getBoundingClientRect()
      return b.right > r.x && b.left < r.x + r.width && b.bottom > r.y && b.top < r.y + r.height
    })
  )
    return { error: 'private' }
  const probes: readonly (readonly [number, number])[] = [
    [0.5, 0.5],
    [0.1, 0.1],
    [0.9, 0.1],
    [0.1, 0.9],
    [0.9, 0.9],
  ]
  for (const [u, v] of probes) {
    // A fractional glyph boundary can hit a neighboring inline box.
    const x = r.x + (r.width < 30 ? r.width / 2 : r.width * u),
      y = r.y + (r.height < 30 ? r.height / 2 : r.height * v)
    if (x >= 0 && y >= 0 && x < innerWidth && y < innerHeight) {
      const surface = deepElementFromPoint(x, y)
      if (
        surface &&
        !composedContains(el, surface) &&
        !composedContains(surface, el) &&
        (!a.offset || surface.closest('dialog,[role=dialog],[aria-modal=true],[popover]'))
      )
        return { error: 'covered' }
    }
  }
  const clip = {
    x: Math.round(r.x + scrollX),
    y: Math.round(r.y + scrollY),
    width: Math.round(r.width),
    height: Math.round(r.height),
  }
  const rows = a.kind === 'list' ? list(el) : []
  const text = a.kind === 'value' ? norm((el as HTMLElement).innerText ?? el.textContent) : ''
  const headers = tableData(el, a).headers
  return {
    anchor: a,
    reading: {
      clip,
      kind: a.kind,
      text,
      headers,
      rows,
      caption:
        [...new Set([a.title, a.rowKey, a.column || a.label].filter(Boolean))].join(' · ').slice(0, 120) ||
        (norm(el.getAttribute('aria-label')) || norm(document.title) || location.hostname).slice(0, 120),
    },
  }
}
