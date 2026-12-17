// 服务器网关客户端原型（独立实验，不集成进启动器）
// 目标：只维持在线状态、不转发消息。当前实现到凭据获取 + Noise XX 握手消息1/2 解析。
// 用法：LAUNCHER_URL=... LAUNCHER_USER=... LAUNCHER_PASS=... ACCOUNT_ID=4 node gateway-client.mjs
// 凭据只经环境变量传入，不落盘、不打印。
import crypto from 'node:crypto';

const BASE = process.env.LAUNCHER_URL;
const USER = process.env.LAUNCHER_USER;
const PASS = process.env.LAUNCHER_PASS;
const ACCT = process.env.ACCOUNT_ID || '4';
if (!BASE || !USER || !PASS) { console.error('缺少 LAUNCHER_URL/USER/PASS 环境变量'); process.exit(2); }

const jar = new Map();
const cookieHeader = () => [...jar].map(([k, v]) => `${k}=${v}`).join('; ');
async function req(path, opts = {}) {
  const r = await fetch(BASE + path, {
    ...opts,
    headers: { 'Content-Type': 'application/json', 'User-Agent': 'Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/130 Mobile Safari/537.36', Origin: 'https://muse.ai', Referer: 'https://muse.ai/', ...(jar.size ? { Cookie: cookieHeader() } : {}), ...(opts.headers || {}) },
  });
  const set = r.headers.getSetCookie?.() || [];
  for (const s of set) { const [kv] = s.split(';'); const i = kv.indexOf('='); if (i > 0) jar.set(kv.slice(0, i).trim(), kv.slice(i + 1).trim()); }
  return r;
}

// 1. 登录启动器，抓账号首页 __HATCH_GATEWAY_INIT__
let r = await req('/api/auth/login', { method: 'POST', body: JSON.stringify({ username: USER, password: PASS }) });
console.log('launcher login:', r.status);
r = await req(`/muse/${ACCT}/`);
const html = await r.text();
const marker = '__HATCH_GATEWAY_INIT__=';
const idx = html.indexOf(marker + '{"version"');
if (idx < 0) { console.error('首页无 gateway init（账号未登录？）'); process.exit(1); }
// 平衡括号截取 JSON
let depth = 0, end = idx + marker.length;
for (let i = end; i < html.length; i++) {
  if (html[i] === '{') depth++;
  else if (html[i] === '}' && --depth === 0) { end = i + 1; break; }
}
const init = JSON.parse(html.slice(idx + marker.length, end));
console.log('gateway init keys:', Object.keys(init).join(','));
console.log('attestationTier:', init.attestationTier, 'authToken len:', init.authToken?.length,
  'noiseNotaryToken prefix:', String(init.noiseNotaryToken || '').split('.')[0],
  'len:', init.noiseNotaryToken?.length);

// 2. 网关令牌刷新端点 POST /api/hatch/token {vmAddress, vmName, force_refresh}
r = await req(`/muse/${ACCT}/api/hatch/token`, {
  method: 'POST',
  body: JSON.stringify({ vmAddress: init.gatewayUrl, vmName: init.vmName, force_refresh: true }),
});
const tokenBody = await r.text();
console.log('POST /api/hatch/token:', r.status, 'len:', tokenBody.length,
  tokenBody.startsWith('{') ? 'keys:' + Object.keys(JSON.parse(tokenBody)).join(',') : tokenBody.slice(0, 80));

// 3. notary 委托令牌端点 POST /api/hatch/noise-notary-token {vmName}
r = await req(`/muse/${ACCT}/api/hatch/noise-notary-token`, {
  method: 'POST', body: JSON.stringify({ vmName: init.vmName }),
});
console.log('POST /api/hatch/noise-notary-token:', r.status, (await r.text()).slice(0, 80));

// 4. Noise XX 握手消息1：e, encryptAndHash(empty payload)
//    SymmetricState: h=ck=pad32(protocolName); mixHash(empty prologue)
const sha256 = b => crypto.createHash('sha256').update(b).digest();
const hkdf2 = (ck, ikm) => {
  const temp = crypto.createHmac('sha256', ck).update(ikm).digest();
  const o1 = crypto.createHmac('sha256', temp).update(Buffer.from([1])).digest();
  const o2 = crypto.createHmac('sha256', temp).update(Buffer.concat([o1, Buffer.from([2])])).digest();
  return [o1, o2];
};
class CipherState {
  constructor(k) { this.k = k; this.n = 0n; }
  nonce() { const b = Buffer.alloc(12); b.writeBigUInt64LE(this.n++, 4); return b; }
  encryptWithAd(ad, pt) {
    if (!this.k) return pt;
    const c = crypto.createCipheriv('aes-256-gcm', this.k, this.nonce());
    c.setAAD(ad);
    return Buffer.concat([c.update(pt), c.final(), c.getAuthTag()]);
  }
}
class SymmetricState {
  constructor() {
    const name = Buffer.from('Noise_XX_25519_AESGCM_SHA256');
    this.h = Buffer.alloc(32); name.copy(this.h);
    this.ck = Buffer.from(this.h);
    this.cipher = new CipherState(null);
    this.mixHash(Buffer.alloc(0));
  }
  mixHash(d) { this.h = sha256(Buffer.concat([this.h, d])); }
  mixKey(ikm) { const [ck, k] = hkdf2(this.ck, ikm); this.ck = ck; this.cipher = new CipherState(k); }
  encryptAndHash(pt) { const c = this.cipher.encryptWithAd(this.h, pt); this.mixHash(c); return c; }
}
const eph = crypto.generateKeyPairSync('x25519');
const ephPub = eph.publicKey.export({ type: 'spki', format: 'der' }).subarray(-32);
const sym = new SymmetricState();
sym.mixHash(ephPub);
const msg1 = Buffer.concat([ephPub, sym.encryptAndHash(Buffer.alloc(0))]);
console.log('noise msg1 bytes:', msg1.length);

// 5. 连网关 WS：经启动器代理（直连被本机出口拦截），手写升级以携带启动器登录 Cookie
import https from 'node:https';
const gw = new URL(init.gatewayUrl);
const wsPath = `/muse/${ACCT}/@/${gw.hostname}/?vm_id=${init.vmName}&auth_token=${encodeURIComponent(init.authToken)}&request_id=${crypto.randomUUID()}`;
console.log('ws via launcher proxy host:', gw.hostname, 'path: /v1/noise');
const key = crypto.randomBytes(16).toString('base64');
const reqWs = https.request(BASE + wsPath, {
  headers: {
    Connection: 'Upgrade', Upgrade: 'websocket',
    'Sec-WebSocket-Key': key, 'Sec-WebSocket-Version': '13',
    Cookie: cookieHeader(), Origin: 'https://muse.ai',
  },
});
reqWs.on('upgrade', (res, socket) => {
  console.log('ws upgrade:', res.statusCode);
  // 发送 msg1（客户端帧需掩码）
  const mask = crypto.randomBytes(4);
  const masked = Buffer.from(msg1.map((b, i) => b ^ mask[i % 4]));
  const head = Buffer.from([0x82, 0x80 | msg1.length]);
  socket.write(Buffer.concat([head, mask, masked]));
  console.log('sent msg1, waiting msg2...');
  socket.on('data', d => {
    console.log('ws data bytes:', d.length, 'head hex:', d.subarray(0, 24).toString('hex'));
    socket.destroy(); process.exit(0);
  });
  setTimeout(() => { console.log('no msg2 in 15s'); socket.destroy(); process.exit(0); }, 15000);
});
reqWs.on('response', res => { console.log('ws upgrade refused:', res.statusCode); res.resume(); });
reqWs.on('error', e => console.log('ws error:', e.message));
reqWs.end();
