# 登录链路回归测试（模拟上游）

不需要真实 muse.ai 账号：本地起三个模拟上游（主站 / auth.muse.ai / Facebook），
把启动器指过去，验证「跨域登录跳转 → 回调 → 登录后继续使用」整条链。

## 运行

```bash
# 1) 模拟上游（主站 18080 / auth 18081 / facebook 18082）+ WebSocket 回声 18083
python3 tests/login-flow/mock-upstream.py &
python3 tests/login-flow/ws-echo-server.py &

# 2) 构建并启动启动器（数据目录用临时目录）
dotnet publish src/MuseLauncher.Web -c Release -o /tmp/ml-publish
cd /tmp/ml-publish
ASPNETCORE_URLS=http://127.0.0.1:16662 \
MUSEL_MUSE_ORIGIN=http://127.0.0.1:18080 \
MUSEL_UPSTREAM_MAP='auth.muse.ai=http://127.0.0.1:18081,www.facebook.com=http://127.0.0.1:18082,facebook.com=http://127.0.0.1:18082,ws.muse.ai=http://127.0.0.1:18083' \
dotnet MuseLauncher.Web.dll &

# 3) 测试（登录链 29 项 + 路由桥 13 项 + WebSocket 1 项）
LAUNCHER_DATA=/tmp/ml-publish/data python3 tests/login-flow/test-login-flow.py
node tests/login-flow/test-bridge.js
python3 tests/login-flow/test-ws.py
```

> `MUSEL_MUSE_ORIGIN` / `MUSEL_UPSTREAM_MAP` 只用于本地联调，生产环境不要设置。
> 某些沙箱环境会拦截 .NET 的双栈 IPv6 socket（连接被重置），此时给启动器进程加
> `DOTNET_SYSTEM_NET_DISABLEIPV6=1` 即可。
