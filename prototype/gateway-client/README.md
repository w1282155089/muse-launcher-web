# 服务器网关客户端原型

独立实验程序，只维持在线状态、不转发消息，不集成进启动器。

## 运行

```bash
LAUNCHER_URL=https://<启动器地址> LAUNCHER_USER=<账号> LAUNCHER_PASS=<密码> ACCOUNT_ID=4 \
  node gateway-client.mjs
```

凭据只经环境变量传入，不落盘、不打印 token 值。

## 现状（2026-12-16 实测）

- ✅ 启动器登录、抓首页 `__HATCH_GATEWAY_INIT__` 凭据
  （authToken + 已背书 endorsement 形式 noiseNotaryToken）
- ✅ Noise XX 消息1 构造（32 字节）
- ⚠️ `/api/hatch/token`、`/api/hatch/noise-notary-token` 经代理直调返回 403
- ❌ 经启动器代理 WS 升级返回 502，未收到握手消息2
- ❌ CVM 签名密钥在浏览器 IndexedDB，服务器无法自行背书新 token

协议细节与卡点见 `../../docs/gateway-prototype-protocol.md`。
