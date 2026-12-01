#!/usr/bin/env node
// Verifies that the built documentation site has the same pages in every locale.
//
// Usage: node scripts/pages-count-check.mjs docs/.vitepress/dist

import { readdirSync, statSync } from 'node:fs'
import { dirname, join, relative, resolve, sep } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = join(dirname(fileURLToPath(import.meta.url)), '..')
const dist = process.argv[2]
  ? resolve(process.cwd(), process.argv[2])
  : join(root, 'docs/.vitepress/dist')
const locales = ['zh', 'ja', 'ko']

function htmlPages(directory, base = directory) {
  const pages = []

  for (const entry of readdirSync(directory)) {
    const path = join(directory, entry)

    if (statSync(path).isDirectory()) {
      pages.push(...htmlPages(path, base))
    } else if (entry.endsWith('.html') && entry !== '404.html') {
      pages.push(relative(base, path).split(sep).join('/'))
    }
  }

  return pages.sort()
}

const allPages = htmlPages(dist)
const rootPages = allPages
  .filter((page) => !locales.includes(page.split('/')[0]))
  .sort()

let failed = false

console.log(`English: ${rootPages.length} page(s)`)

for (const locale of locales) {
  const localized = allPages
    .filter((page) => page.startsWith(`${locale}/`))
    .map((page) => page.slice(locale.length + 1))
    .sort()
  console.log(`${locale}: ${localized.length} page(s)`)

  if (localized.length !== rootPages.length) {
    console.log(`::error::${locale}: ${localized.length} pages, expected ${rootPages.length}`)
    failed = true
  }

  const missing = rootPages.filter((page) => !localized.includes(page))
  const extra = localized.filter((page) => !rootPages.includes(page))

  for (const page of missing) {
    console.log(`::error::${locale}: missing ${page}`)
    failed = true
  }

  for (const page of extra) {
    console.log(`::error::${locale}: unexpected ${page}`)
    failed = true
  }
}

if (failed) {
  process.exit(1)
}

console.log('Documentation page parity: OK')
