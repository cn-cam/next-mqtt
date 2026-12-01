#!/usr/bin/env node
// Fails when a translated page drifts structurally from its English source.
//
// The i18n baseline only guards line-count coverage, which still allowed a
// page to lose a section, a checklist item or a table row. This check compares
// headings, task-list items and table rows for every page in zh, ja and ko.
//
// Usage: node scripts/docs-consistency.mjs

import { readdirSync, readFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = join(dirname(fileURLToPath(import.meta.url)), '..')
const docs = join(root, 'docs')
const locales = ['zh', 'ja', 'ko']
const ignored = new Set(['changelog.md', 'development-log.md'])

function stats(path) {
  const lines = readFileSync(path, 'utf8').split(/\r?\n/)

  return {
    h2: lines.filter((line) => /^## /.test(line)).length,
    h3: lines.filter((line) => /^### /.test(line)).length,
    tasks: lines.filter((line) => /^- \[[ x]\]/.test(line)).length,
    rows: lines.filter((line) => /^\|/.test(line)).length,
  }
}

const pages = readdirSync(docs)
  .filter((name) => name.endsWith('.md') && !ignored.has(name))
  .sort()

const adrPages = readdirSync(join(docs, 'adr'))
  .filter((name) => name === 'index.md' || /^\d.*\.md$/.test(name))
  .map((name) => `adr/${name}`)
  .sort()

pages.push(...adrPages)
pages.push('legal/third-party-licenses.md')

const labels = {
  h2: 'level-2 headings',
  h3: 'level-3 headings',
  tasks: 'task-list items',
  rows: 'table rows',
}

const violations = []

for (const page of pages) {
  const english = stats(join(docs, page))

  for (const locale of locales) {
    let translated

    try {
      translated = stats(join(docs, locale, page))
    } catch {
      violations.push(`${locale}/${page}: missing translation`)
      continue
    }

    const differences = Object.keys(labels)
      .filter((key) => english[key] !== translated[key])
      .map((key) => `${labels[key]} ${translated[key]}/${english[key]}`)

    if (differences.length > 0) {
      violations.push(`${locale}/${page}: ${differences.join(', ')}`)
    }
  }
}

if (violations.length > 0) {
  console.log('Documentation consistency: violations found')
  for (const violation of violations) {
    console.log(`  ${violation}`)
  }
  console.log('')
  console.log('Keep the heading, task-list and table structure aligned across locales.')
  process.exit(1)
}

// The README quick starts are copied into several files; a missing or extra
// published port is easy to miss in review. Compare the two registry examples
// in every README; the optional TLS example intentionally publishes more ports.
const readmes = readdirSync(root).filter((name) => /^README.*\.md$/.test(name)).sort()
let expectedPorts = null

for (const page of readmes) {
  const text = readFileSync(join(root, page), 'utf8')
  const blocks = [...text.matchAll(/```bash\r?\n([\s\S]*?)```/g)]
    .filter((block) => block[1].includes('docker run'))
    .map((block) => [...block[1].matchAll(/-p\s+(\d+):/g)].map((match) => match[1]).sort())

  if (blocks.length < 2) {
    violations.push(`${page}: expected GHCR and Docker Hub docker run examples`)
    continue
  }

  if (blocks[0].join(',') !== blocks[1].join(',')) {
    violations.push(`${page}: registry examples publish ${blocks[0].join(', ')} and ${blocks[1].join(', ')}`)
  }

  if (expectedPorts === null) {
    expectedPorts = blocks[0]
  } else if (blocks[0].join(',') !== expectedPorts.join(',')) {
    violations.push(`${page}: quick start publishes ${blocks[0].join(', ') || 'no ports'}; expected ${expectedPorts.join(', ')}`)
  }
}

if (violations.length > 0) {
  console.log('Documentation consistency: violations found')
  for (const violation of violations) {
    console.log(`  ${violation}`)
  }
  console.log('')
  console.log('Keep the README docker run ports identical in every locale and registry example.')
  process.exit(1)
}

console.log(`Documentation consistency: OK (${pages.length} page(s) × ${locales.length} locale(s))`)
