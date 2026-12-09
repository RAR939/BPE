// Run inside the existing BPE web directory; preserves the existing lock graph.
// This is an offline delta, not a replacement for the repository's lockfile.
import fs from 'node:fs'
const file = new URL('./package-lock.json', import.meta.url)
const lock = JSON.parse(fs.readFileSync(file, 'utf8'))
const manifest = JSON.parse(fs.readFileSync(new URL('./package.json', import.meta.url), 'utf8'))
if (lock.lockfileVersion !== 3 || lock.name !== 'bpe-web' || !lock.packages?.['']) throw new Error('Expected BPE npm lockfile v3')
if (manifest.dependencies['react-router-dom'] !== '6.30.3') throw new Error('Expected react-router-dom 6.30.3')
const root = lock.packages['']
for (const [k,v] of Object.entries(root.dependencies)) if (k !== 'react-router-dom' && manifest.dependencies[k] !== v) throw new Error(`Dependency changed: ${k}; run npm install --package-lock-only instead`)
for (const [k,v] of Object.entries(manifest.dependencies)) if (k !== 'react-router-dom' && root.dependencies[k] !== v) throw new Error(`Dependency changed: ${k}; run npm install --package-lock-only instead`)
if (JSON.stringify(root.devDependencies) !== JSON.stringify(manifest.devDependencies)) throw new Error('Dev dependencies changed; run npm install --package-lock-only instead')
const common = {license:'MIT',engines:{node:'>=14.0.0'}}
const entries = {
  'node_modules/@remix-run/router': {version:'1.23.2',resolved:'https://registry.npmjs.org/@remix-run/router/-/router-1.23.2.tgz',integrity:'sha512-Ic6m2U/rMjTkhERIa/0ZtXJP17QUi2CbWE7cqx4J58M8aA3QTfW+2UlQ4psvTX9IO1RfNVhK3pcpdjej7L+t2w==',...common},
  'node_modules/react-router': {version:'6.30.3',resolved:'https://registry.npmjs.org/react-router/-/react-router-6.30.3.tgz',integrity:'sha512-XRnlbKMTmktBkjCLE8/XcZFlnHvr2Ltdr1eJX4idL55/9BbORzyZEaIkBFDhFGCEWBBItsVrDxwx3gnisMitdw==',license:'MIT',dependencies:{'@remix-run/router':'1.23.2'},engines:common.engines,peerDependencies:{react:'>=16.8'}},
  'node_modules/react-router-dom': {version:'6.30.3',resolved:'https://registry.npmjs.org/react-router-dom/-/react-router-dom-6.30.3.tgz',integrity:'sha512-pxPcv1AczD4vso7G4Z3TKcvlxK7g7TNt3/FNGMhfqyntocvYKj+GCatfigGDjbLozC4baguJ0ReCigoDJXb0ag==',license:'MIT',dependencies:{'@remix-run/router':'1.23.2','react-router':'6.30.3'},engines:common.engines,peerDependencies:{react:'>=16.8','react-dom':'>=16.8'}},
}
for (const [path,entry] of Object.entries(entries)) if (lock.packages[path] && lock.packages[path].version !== entry.version) throw new Error(`Already locked different ${path}; use npm install --package-lock-only`)
root.dependencies['react-router-dom'] = '6.30.3'
Object.assign(lock.packages, entries)
lock.packages = Object.fromEntries(Object.entries(lock.packages).sort(([a],[b]) => a < b ? -1 : a > b ? 1 : 0))
fs.writeFileSync(file, JSON.stringify(lock,null,2)+'\n')
console.log('package-lock.json updated: React Router 6.30.3 + @remix-run/router 1.23.2')
