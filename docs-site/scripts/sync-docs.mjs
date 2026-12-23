import { existsSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, posix, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const source = join(root, 'docs');
const target = resolve(dirname(fileURLToPath(import.meta.url)), '..', 'src', 'content', 'docs');

const fixed = [
  ['funcionamiento.md', 'index.md'],
  ['servicio-correo.md', 'servicio-correo.md'],
  ['despliegue.md', 'despliegue.md'],
  ['estandar-servicio.md', 'estandar-servicio.md'],
];

const published = new Map();
const missing = [];
for (const [from, to] of fixed) {
  if (!existsSync(join(source, from))) {
    missing.push(from);
  }
  published.set(from, to);
}
if (missing.length > 0) {
  console.error(`Faltan documentos publicados en docs/: ${missing.join(', ')}`);
  process.exit(1);
}

for (const name of readdirSync(join(source, 'adr')).sort()) {
  if (name.endsWith('.md') && name !== 'plantilla.md') {
    published.set(`adr/${name}`, `adr/${name}`);
  }
}

rmSync(target, { recursive: true, force: true });
mkdirSync(target, { recursive: true });

function slugOf(destination) {
  const slug = destination.replace(/\.md$/, '');
  return slug === 'index' ? '/docs/' : `/docs/${slug}/`;
}

function rewriteLinks(text, from) {
  return text.replace(/\[([^\]]*)\]\(([^)\s]+\.md)(#[^)\s]*)?\)/g, (match, label, href, anchor) => {
    if (/^https?:\/\//i.test(href)) {
      return match;
    }
    const resolved = posix.normalize(posix.join(posix.dirname(from), href));
    const destination = published.get(resolved);
    if (destination === undefined) {
      return label;
    }
    return `[${label}](${slugOf(destination)}${anchor ?? ''})`;
  });
}

for (const [from, to] of published) {
  const lines = readFileSync(join(source, from), 'utf8').replace(/^\uFEFF/, '').split(/\r?\n/);
  const index = lines.findIndex((line) => line.startsWith('# '));
  const fallback = posix.basename(from, '.md');
  const title = index >= 0 ? lines[index].slice(2).trim() : fallback;
  if (index >= 0) {
    lines.splice(index, 1);
  }
  const escaped = title.replace(/\\/g, '\\\\').replace(/"/g, '\\"');
  const body = rewriteLinks(lines.join('\n'), from);
  const output = join(target, to);
  mkdirSync(dirname(output), { recursive: true });
  writeFileSync(output, `---\ntitle: "${escaped}"\n---\n${body}`);
}

console.log(`Sincronizados ${published.size} documentos.`);
