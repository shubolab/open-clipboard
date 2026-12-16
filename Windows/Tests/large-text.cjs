// A reproducible, non-private fixture for Ctrl+I in --demo. The small
// renderer limit applies to each line, never to the combined output.
const fs = require('node:fs');
const path = require('node:path');

const body = '清晨的湖面 🌿 2026 · Open Clipboard / '.repeat(4800);
const lines = [1, 2, 3, 4].map(i => 'OC-WIN-621-41 第' + i + '段 ' + body + '尾' + i);
const content = lines.join('\r\n');
const dir = path.resolve(__dirname, '../.build/live');
fs.mkdirSync(dir, { recursive: true });
const dest = path.join(dir, 'OC-WIN-621-41-long.txt');
if (!fs.existsSync(dest)) fs.writeFileSync(dest, content, { flag: 'wx' });
if (fs.readFileSync(dest, 'utf8') !== content) throw new Error('Fixture path already contains different data');
console.log(dest);
console.log(lines.length + ' lines, ' + content.length + ' UTF-16 code units, ' + Buffer.byteLength(content, 'utf8') + ' bytes');
