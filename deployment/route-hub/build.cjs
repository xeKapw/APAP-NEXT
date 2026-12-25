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
const version = require('node:crypto').createHash('sha256')
  .update(fs.readFileSync('site/hub.js'))
  .update(fs.readFileSync('site/hub.css'))
  .digest('hex').slice(0, 12)
fs.writeFileSync(
  'site/index.html',
  `<!doctype html><html lang="zh-CN" data-palette="star"><head><meta charset="UTF-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>创意工坊 · APAP NEXT</title><link rel="stylesheet" href="./hub.css?v=${version}"><script defer src="./hub.js?v=${version}"></script></head><body><div id="root"></div></body></html>`,
)
