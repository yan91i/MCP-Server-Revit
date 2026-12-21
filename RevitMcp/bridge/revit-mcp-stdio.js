#!/usr/bin/env node
// stdio <-> Streamable HTTP bridge for Revit MCP.
// For MCP clients that only support stdio (e.g. Claude Desktop). Requires Node 18+ (built-in fetch).
// Usage: node revit-mcp-stdio.js [url]   (default http://localhost:8765/mcp)
// Env:   REVIT_MCP_URL, REVIT_MCP_TOKEN
'use strict';
const readline = require('readline');

const url = process.argv[2] || process.env.REVIT_MCP_URL || 'http://localhost:8765/mcp';
const token = process.env.REVIT_MCP_TOKEN || '';
let sessionId = null;
let chain = Promise.resolve();

function send(obj) { process.stdout.write(JSON.stringify(obj) + '\n'); }
function log(...a) { process.stderr.write('[revit-mcp-bridge] ' + a.join(' ') + '\n'); }

async function forward(line) {
  let msg;
  try { msg = JSON.parse(line); } catch (e) { log('invalid JSON from client:', e.message); return; }
  const ids = (Array.isArray(msg) ? msg : [msg]).filter(m => m && m.id !== undefined && m.method).map(m => m.id);
  try {
    const headers = { 'Content-Type': 'application/json', 'Accept': 'application/json, text/event-stream' };
    if (sessionId) headers['Mcp-Session-Id'] = sessionId;
    if (token) headers['Authorization'] = 'Bearer ' + token;
    const res = await fetch(url, { method: 'POST', headers, body: line });
    const sid = res.headers.get('mcp-session-id');
    if (sid) sessionId = sid;
    if (res.status === 202 || res.status === 204) return;
    const text = await res.text();
    if (!res.ok && !text.startsWith('{') && !text.startsWith('[')) throw new Error(`HTTP ${res.status}`);
    if (!text) return;
    const body = JSON.parse(text);
    if (!res.ok && !body.jsonrpc) throw new Error(`HTTP ${res.status}: ${body.error || text}`);
    send(body);
  } catch (e) {
    log('request failed:', e.message);
    for (const id of ids) {
      send({ jsonrpc: '2.0', id, error: { code: -32000, message: `Revit MCP server not reachable at ${url}. Is Revit running and the "MCP Server" button ON? (${e.message})` } });
    }
  }
}

const rl = readline.createInterface({ input: process.stdin, terminal: false });
rl.on('line', line => {
  if (!line.trim()) return;
  chain = chain.then(() => forward(line));
});
rl.on('close', () => chain.then(() => process.exit(0)));
log('forwarding stdio to', url);
