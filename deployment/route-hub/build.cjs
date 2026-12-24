const path = require('node:path')
const fs = require('node:fs')
const modules = path.resolve(__dirname, '../../web/node_modules')
const esbuild = require(path.join(modules, 'esbuild'))
process.chdir(__dirname)
fs.mkdirSync('site', { recursive: true })
esbuild.buildSync({
  absWorkingDir: __dirname,
  entryPoints: ['hub.jsx'],
  nodePaths: [modules],
  bundle: true,
  minify: true,
  legalComments: 'inline',
  outfile: 'site/hub.js',
})
const css = ['../../web/src/theme.css', '../../web/src/skins.css', 'hub.css']
  .map((f) => fs.readFileSync(f, 'utf8'))
  .join('\n')
  .replace(/url\('\.\/\w+\.svg'\)/g, 'none')
fs.writeFileSync('site/hub.css', esbuild.transformSync(css, { loader: 'css', minify: true }).code)
fs.writeFileSync(
  'site/index.html',
  '<!doctype html><html lang="zh-CN" data-palette="star"><head><meta charset="UTF-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>资源工坊 · APAP NEXT</title><link rel="stylesheet" href="./hub.css"><script defer src="./hub.js"></script></head><body><div id="root"></div></body></html>',
)
