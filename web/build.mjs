import {build} from 'esbuild'
import {rm, mkdir, cp} from 'node:fs/promises'
await rm('dist',{recursive:true,force:true})
await mkdir('dist/extension',{recursive:true})
const opts = {bundle:true, format:'iife', target:'chrome120', legalComments:'none', charset:'utf8'}
await build({...opts,entryPoints:['src/embedded.ts'],outfile:'dist/picker.js'})
await build({...opts,entryPoints:['src/extension.ts','src/worker.ts'],outdir:'dist/extension'})
await cp('public','dist/extension',{recursive:true})
