# 网关客户端原型协议细节（2026-12-16 实测）

来源：账号 4 首页 `__HATCH_GATEWAY_INIT__` 与页面 JS chunks（119 个）静态分析 + 原型实测。
不含任何真实 token/cookie 值。

## 凭据获取

- 首页 init 字段：`version, gatewayUrl, vmName, authToken, noiseNotaryToken,
  attestationTier(prod), attestationDowngradeAllowed, credentialSession{ownerId,sessionBindingId},
  cvmRolloutStatus, cvmReplacementEnabled`。
- 首页下发的 `noiseNotaryToken` 已是 `endorsement.*` 形式（约 575 字符），
  即服务端已背书，页面可直接用。
- 刷新端点（页面代码确认）：
  - `POST /api/hatch/token {vmAddress, vmName, force_refresh}` → `{token, notary_token}`；
    其中 `notary_token` 若为 `delegation.*` 形式，页面用本地 CVM 签名密钥
    `endorse(token, "/v1/noise")` 背书成 `endorsement.v1.*` 形式
    （格式正则 `endorsement\.v1\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]{86}\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]{86}`）。
  - `POST /api/hatch/noise-notary-token {vmName}` → 委托令牌（页面兜底路径）。
- 实测：经启动器代理直接调上面两个端点均返回 403（页面内 fetch 正常，
  疑似需要页面上下文的额外校验）；但首页 init 已带完整凭据，
  原型走「抓首页 init」即可拿到 authToken + 已背书 notary token。

## CVM 签名密钥（关键卡点）

- 背书密钥按 VM 存放在浏览器本地（IndexedDB），enrollment 时注册；
  页面代码模块 176585：`get(vmName)` 取不到抛
  `HatchCvmNotarySigningKeyUnavailableError`。
- 凭据构造还涉及 recoveryKey → rvKey 派生（`deriveVmKey(recoveryKey, vmId)`），
  消息 3 凭据含 notaryToken 与 rvKey 相关证明。
- 结论：服务器原型没有浏览器里的 CVM 签名密钥，无法自行背书新的
  delegation token；只能用首页下发的已背书 token，且过期后无法刷新背书。
  这是原型能否长期维持在线的决定性卡点，需用户决定是否导出/迁移该密钥
  （涉及账号安全，不可绕过 attestation）。

## Noise 握手（页面代码确认）

- `Noise_XX_25519_AESGCM_SHA256`，标准 SymmetricState：
  h=ck=协议名补零到 32 字节，mixHash(空 prologue)；
  HKDF-SHA256 两输出 mixKey；AES-256-GCM，nonce 为 4 字节零 + 8 字节小端计数。
- 消息1：`e(32) || encryptAndHash(payload)`，payload 可为空 → 32 字节。
- 消息2：`e(32) || encryptAndHash(s 静态公钥)(48) || encryptAndHash(payload)`，
  最短 96 字节；payload 含 attestation 相关数据。
- 消息3：`encryptAndHash(s 静态公钥)(48) || encryptAndHash(凭据 protobuf)`，
  客户端静态密钥对为临时生成（非持久身份）。
- split 后双向 CipherState；传输帧 protobuf `NoiseTransportFrame`
  （noise_transport.proto / ingress_rev_proxy：chunk_id, chunk_index,
  total_chunks, payload），内层 zstd 压缩后为 RPC。

## WebSocket 连接

- 网关地址 `wss://{vm}.metaaivm.com/`；shared agent 固定 ingress 路径含
  `/v1/noise`，查询参数 `vm_id, auth_token, app_id, request_id`。
- 实测：本机直连网关被出口拦截（1006）；经启动器代理
  `/muse/{id}/@/{host}/...` 升级返回 502（参数组合/Origin 校验未对齐，
  浏览器经同一代理正常）。主账号确切 URL 参数组合尚未从混淆代码中完全确认。

## 原型现状

`prototype/gateway-client/gateway-client.mjs`（Node，无第三方依赖）已实现：
启动器登录 → 抓首页 init 凭据 → 两个凭据端点探活 → Noise 消息1 构造 →
经代理 WS 升级尝试。实测：凭据获取通，WS 升级 502，未收到消息2。

## 下一步缺什么

1. 主账号 WS URL 确切参数（需从浏览器实际连接记录或进一步逆向 URL 构造模块）。
2. CVM 签名密钥的合规获取方式（决定 token 过期后能否续背书）。
3. 消息2 attestation payload 解析与校验、消息3 凭据 protobuf 字段定义。
4. 多端共存语义实测（服务器与浏览器同连是否互踢）。
