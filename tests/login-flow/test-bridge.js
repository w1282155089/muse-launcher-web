const fs = require('fs');
const vm = require('vm');

async function main() {
  const base = process.env.LAUNCHER_BASE || 'http://127.0.0.1:16662';
  const login = await fetch(base + '/api/auth/login', { method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ username: 'admin', password: 'test-password-123' }) });
  const cookie = (login.headers.get('set-cookie') || '').split(';')[0];
  const html = await (await fetch(base + '/muse/1/', { headers: { Cookie: cookie } })).text();
  const m = html.match(/<script data-muse-web-bridge>([\s\S]*?)<\/script>/);
  if (!m) { console.log('FAIL bridge not found'); process.exit(1); }
  const calls = { fetch: [], ws: [], open: [], xhr: [], history: [] };
  const listeners = {};
  const sandbox = {
    console, URL, Request, MessageEvent: class { constructor(type, init) { this.type = type; Object.assign(this, init); } },
    location: new URL('http://127.0.0.1:16662/muse/1/home'),
    navigator: { sendBeacon: (u) => { calls.fetch.push('beacon:' + u); return true; } },
    document: { addEventListener: (t, fn) => { listeners[t] = fn; } },
    history: { state: null,
               pushState: function (s, t, u) { calls.history.push('push:' + u); },
               replaceState: function (s, t, u) { calls.history.push('replace:' + u);
                 sandbox.location = new URL(u, sandbox.location.href); } },
    fetch: function (input) { calls.fetch.push(typeof input === 'string' ? input : input.url); return Promise.resolve(); },
    XMLHttpRequest: class { open(method, url) { calls.xhr.push(url); } },
    EventSource: class { constructor(url) { calls.fetch.push('es:' + url); } },
    WebSocket: class { constructor(url) { calls.ws.push(url); } },
    Worker: class { constructor(url) { calls.fetch.push('worker:' + url); } },
    open: function (u) { calls.open.push(u); },
    addEventListener: (t, fn) => { listeners['window:' + t] = fn; },
    dispatchEvent: (e) => { calls.fetch.push('dispatch:' + e.origin + ':' + JSON.stringify(e.data)); return true; },
  };
  sandbox.window = sandbox;
  sandbox.self = sandbox;
  vm.createContext(sandbox);
  vm.runInContext(m[1], sandbox);

  let fails = 0;
  const check = (name, cond, extra) => { console.log((cond ? 'PASS ' : 'FAIL ') + name + (cond ? '' : ' ' + extra)); if (!cond) fails++; };

  await sandbox.fetch('/api/me');
  await sandbox.fetch('https://muse.ai/api/me');
  await sandbox.fetch('https://auth.muse.ai/api/who');
  await sandbox.fetch('https://www.facebook.com/dialog/oauth?x=1');
  await sandbox.fetch('https://example.com/evil');
  await sandbox.fetch(new Request('http://127.0.0.1:16662/api/me'));
  await sandbox.fetch('/muse/1/api/me');
  check('fetch root-relative', calls.fetch[0] === '/muse/1/api/me', calls.fetch[0]);
  check('fetch muse absolute (no slice bug)', calls.fetch[1] === '/muse/1/api/me', calls.fetch[1]);
  check('fetch auth absolute', calls.fetch[2] === '/muse/1/@/auth.muse.ai/api/who', calls.fetch[2]);
  check('fetch fb absolute', calls.fetch[3] === '/muse/1/@/www.facebook.com/dialog/oauth?x=1', calls.fetch[3]);
  check('fetch external untouched', calls.fetch[4] === 'https://example.com/evil', calls.fetch[4]);
  check('fetch Request object', calls.fetch[5] === 'http://127.0.0.1:16662/muse/1/api/me', calls.fetch[5]);
  check('fetch already prefixed', calls.fetch[6] === '/muse/1/api/me', calls.fetch[6]);

  new sandbox.WebSocket('wss://muse.ai/ws/chat');
  new sandbox.WebSocket('wss://auth.muse.ai/ws');
  check('ws muse mapped', calls.ws[0] === 'ws://127.0.0.1:16662/muse/1/ws/chat', calls.ws[0]);
  check('ws auth mapped', calls.ws[1] === 'ws://127.0.0.1:16662/muse/1/@/auth.muse.ai/ws', calls.ws[1]);
  new sandbox.WebSocket('wss://vm-123.metaaivm.com/');
  check('ws gateway mapped', calls.ws[2] === 'ws://127.0.0.1:16662/muse/1/@/vm-123.metaaivm.com/', calls.ws[2]);

  sandbox.history.pushState({}, '', '/chat/123');
  check('history pushState prefixed', calls.history.includes('push:/muse/1/chat/123'), JSON.stringify(calls.fetch));

  sandbox.open('https://auth.muse.ai/login');
  check('window.open mapped', calls.open[0] === 'http://127.0.0.1:16662/muse/1/@/auth.muse.ai/login', calls.open[0]);

  const xhr = new sandbox.XMLHttpRequest(); xhr.open('GET', '/api/me');
  check('xhr mapped', calls.xhr[0] === '/muse/1/api/me', calls.xhr[0]);

  // 地址规范化：桥加载时把 /muse/1/home 规范化为真实路径（服务端注入的 WANT=/）
  check('early url normalization', calls.history.includes('replace:/'), JSON.stringify(calls.history));

  // anchor click：跨域认证链接拦截，站内链接交给 Next SPA 导航
  let prevented = false;
  listeners.click({ button: 0, defaultPrevented: false, preventDefault: () => { prevented = true; },
    target: { closest: () => ({ href: 'https://auth.muse.ai/login', hasAttribute: () => false, getAttribute: () => null }) } });
  check('auth anchor click intercepted', prevented, '');
  let prevented2 = false;
  listeners.click({ button: 0, defaultPrevented: false, preventDefault: () => { prevented2 = true; },
    target: { closest: () => ({ href: 'http://127.0.0.1:16662/chat/123', hasAttribute: () => false, getAttribute: () => null }) } });
  check('in-app anchor left to Next', !prevented2, '');

  console.log(fails ? `FAILURES ${fails}` : 'ALL PASS');
  process.exit(fails ? 1 : 0);
}
main().catch(e => { console.error(e); process.exit(1); });
