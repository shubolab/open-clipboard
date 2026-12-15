// Serve just the local test page, never a directory or an external interface.
const http = require('node:http');
const fs = require('node:fs');
const path = require('node:path');

const server = http.createServer((req, res) => {
  if (req.method !== 'GET' || req.url !== '/' || req.headers.host !== '127.0.0.1:' + server.address().port) {
    res.writeHead(404).end();
    return;
  }
  res.writeHead(200, {
    'Content-Type': 'text/html; charset=UTF-8',
    'Cache-Control': 'no-store',
    'X-Content-Type-Options': 'nosniff',
    'X-Frame-Options': 'DENY'
  });
  res.end(fs.readFileSync(path.join(__dirname, 'PasteTarget.html')));
});

server.listen(0, '127.0.0.1', () => {
  console.log('http://127.0.0.1:' + server.address().port + '/');
});
