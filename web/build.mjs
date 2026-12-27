import { build } from 'esbuild'
import { rm, mkdir, cp } from 'node:fs/promises'
await rm('dist', { recursive: true, force: true })
await mkdir('dist/extension', { recursive: true })
const opts = { bundle: true, format: 'iife', target: 'chrome120', legalComments: 'none', charset: 'utf8' }
await build({ ...opts, entryPoints: ['src/embedded.ts'], outfile: 'dist/picker.js' })
await build({ ...opts, entryPoints: ['src/extension.ts', 'src/worker.ts'], outdir: 'dist/extension' })
await cp('public', 'dist/extension', { recursive: true })

import { Resvg } from '@resvg/resvg-js'
import { readFile, writeFile } from 'node:fs/promises'
const mark = await readFile('../assets/mark.svg')
const sizes = [16, 24, 32, 48, 64, 128, 256]
const header = Buffer.alloc(6 + 16 * sizes.length)
header.writeUInt16LE(1, 2)
header.writeUInt16LE(sizes.length, 4)
const images = []
let offset = header.length
for (const [i, width] of sizes.entries()) {
  const png = new Resvg(mark, { fitTo: { mode: 'width', value: width } }).render().asPng()
  images.push(png)
  const begin = 6 + 16 * i
  header[begin] = header[begin + 1] = width % 256
  header.writeUInt16LE(1, begin + 4)
  header.writeUInt16LE(32, begin + 6)
  header.writeUInt32LE(png.length, begin + 8)
  header.writeUInt32LE(offset, begin + 12)
  offset += png.length
  if ([16, 32, 48, 128].includes(width)) await writeFile('dist/extension/icon' + width + '.png', png)
}
await writeFile('dist/lens.ico', Buffer.concat([header, ...images]))
