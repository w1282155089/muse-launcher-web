# Muse Launcher · Web（云端网页版 · 魔改自 Windows 版）

<p align="center">
  <img src="https://img.shields.io/badge/%E9%AD%94%E6%94%B9-Fork%20%26%20Modified-ff6b35" alt="Modified Fork">
  <img src="https://img.shields.io/badge/%E5%BA%95%E5%BA%A7-seekstars306%2Fmuse--launcher--windows-6e7681" alt="Upstream">
  <img src="https://img.shields.io/badge/ASP.NET%20Core-.NET%208-512BD4" alt=".NET 8">
  <img src="https://img.shields.io/badge/%E9%83%A8%E7%BD%B2-Docker-2496ED" alt="Docker">
  <img src="https://img.shields.io/badge/License-MIT-green" alt="MIT">
</p>

> ## ⚠️ 魔改声明（Modified Fork）
>
> 本项目**不是上游作者的官方版本**，而是基于开源项目 **魔改** 而来的云端网页版，仅供个人使用与学习。
>
> | 项 | 说明 |
> |---|---|
> | **底座（上游）** | [seekstars306/muse-launcher-windows](https://github.com/seekstars306/muse-launcher-windows) — WPF + WebView2 版，其 `MuseLauncher.Core` 被本项目**整体复用** |
> | **参考（未采用代码）** | [seekstars306/muse-launcher](https://github.com/seekstars306/muse-launcher) — Android 版，仅作架构对比 |
> | **上游作者 / 版权** | seekstars306，MIT License，Copyright (c) 2026 |
> | **魔改方 / 本仓库** | w1282155089 · https://github.com/w1282155089/muse-launcher-web |
>
> **魔改内容**：原生桌面外壳 → 云端 B/S 架构；新增服务端多账号会话隔离、全局/账号级 socks5 代理与节点池、宏库 / 节点预设 / 状态诊断 / 合并账号、proxyctl 节点源、**WebDAV 加密云同步**；**移除** WPF 与 WebView2 外壳、自动更新、插件等桌面端能力。
>
> **有问题请提到本仓库 Issues，不要去打扰上游作者**；上游代码的版权与著作权归原作者所有，本项目按 MIT 继续开源。

把 [muse-launcher-windows](https://github.com/seekstars306/muse-launcher-windows) 改造成可部署在云端、浏览器访问的多账号启动器。

**核心思路**：原版是「原生外壳 + WebView2」，每个账号一个隔离的用户数据目录；网页版改为「Web 前端 + ASP.NET Core 后端 + 服务端反向代理」，每个账号一个**服务端隔离会话（独立 Cookie 容器 + 可选独立代理）**，浏览器里用 iframe 承载 muse.ai 页面。原版的业务逻辑几乎全部位于平台无关的 `MuseLauncher.Core`（.NET 8 类库），网页版**直接复用该 Core**，只替换 UI 与浏览器承载层。

---

## 为什么选 Windows 版作为底座

| 维度 | Android 版 | Windows 版（本项目底座） |
|---|---|---|
| 结构 | 单体 `MainActivity.java` 约 1 万行，UI 与逻辑耦合 | `MuseLauncher.Core` 独立类库 + WPF UI，已分层 |
| 可复用性 | 深度绑定 AndroidX WebView / Keystore / SAF | Core 为纯 `net8.0` 类库，可直接搬进服务端 |
| 会话管理 | Android WebView Profile | `SessionCoordinator` + `LruAccountRegistry`，天然对应服务端会话 |
| 代理 | Android Keystore + 系统 VPN | 纯网络实现 `ProxyConnector` / `LoopbackProxyBridge`，服务端可直接用 |
| 改造成本 | 基本重写 | 复用 Core + 新增 Web 前端与代理层 |

结论：**Windows 版可复用，Android 版需重写**，故选 Windows 版。

---

## 架构

```
浏览器
 ├─ Web 前端（index.html / app.js / style.css）  侧栏·抽屉·配置·全局设置
 └─ iframe  ──►  /muse/{账号ID}/...          ──►  后端反向代理 ──► muse.ai
             └─►  /muse/{账号ID}/@/{域名}/... ──►  后端反向代理 ──► auth.muse.ai / Meta / Facebook / Google / Apple（登录跨域跳转不逃出会话）
                                              │
                        ┌─────────────────────┼─────────────────────┐
                        │  每账号独立 BrowserSession                  │
                        │   · 独立 CookieContainer（落盘持久化）       │
                        │   · 独立 HttpClient                         │
                        │   · 可选 LoopbackProxyBridge（http/https/socks5+账密）│
                        │   · HTML 重写：注入 base / 改写 URL / 去 iframe 限制 │
                        │   · 注入脚本：主题 / 自动审批 / 任务探针       │
                        └─────────────────────┬─────────────────────┘
                                              ▼
                                          muse.ai
```

**多账号隔离的实现**：浏览器同源 iframe 默认共享 Cookie，无法隔离。网页版通过 `/muse/{id}/` 路径区分账号，服务端为每个 id 维护**独立的 Cookie 容器与 HTTP 会话**，从根上做到登录态互不串号——这与原版「每账号独立 Profile」等价，只是从客户端搬到了服务端。

---

## 功能对照

| 功能 | 原版 | 网页版 | 说明 |
|---|---|---|---|
| 多账号完全隔离 | ✅ | ✅ | 服务端独立 Cookie 会话，等价实现 |
| 每账号独立代理（http/https/socks5+账密） | ✅ | ✅ | 复用 Core `LoopbackProxyBridge` |
| **多协议代理（vless / vmess / ss / trojan / hy2 / tuic）** | ✅ | ✅ | vless：Reality、ws+tls、grpc、httpupgrade、tcp（含 `xtls-rprx-vision` flow）；vmess：ws+tls、tcp、grpc、h2；由内置内核 sing-box 统一落地为本地 `mixed 127.0.0.1:1081`，上层无感 |
| **代理范围切换** | ✅ 全手机 VPN / 本应用 | ⚠️ 本应用 / 服务端全局 | 网页版没有 TUN 权限：「全手机 VPN」映射为「服务端全局」（订阅拉取、测活等内部出站也走内核）；「分应用代理」不适用 |
| **节点订阅** | ✅ | ✅ | 支持 Base64 / 明文链接 / Clash YAML / sing-box JSON；拉取后可刷新、一键导入节点池 |
| **全局代理多节点管理** | ✅ | ✅ | 工具区进入：开关、节点列表（使用/编辑/测活/删除）、添加节点、从账号预设导入；账号留空时继承“使用中”节点 |
| **账号节点预设** | ✅ | ✅ | 每账号存常用节点，一键“使用”填入；自动同步开关 + 5 秒心跳跟随探测 |
| **状态与诊断 / 节点健康日志** | ✅ | ✅ | 出口 IP、检测次数、最近上报日志；失败自动标记失活；可手动刷新/清空 |
| **宏库（提示词模板一键插入）** | ✅ | ✅ | 工具区进入，内置 4 条模板，可增删改、点击复制 |
| **合并账号（并排多会话）** | ✅ | ✅ | 勾选多个账号在同一屏并排显示，各自仍独立隔离 |
| **proxyctl 节点源** | ✅ | ✅ | 填面板地址+密码拉取其节点（读取 `/api/state` 的 `socks_line`），一键导入全局节点 |
| **WebDAV 云同步（账号 + 登录态）** | ➖ | ✅ | 新增：账号/登录态/头像/代理加密后存到 WebDAV，其他设备拉取同步；支持自动上传 |
| 代理二维码 / 扫码导入 / 复制 | ✅ | ✅ | 账号配置里生成 S5 地址二维码、粘贴导入、复制 |
| 代理测活与协议探测 | ✅ | ✅（测活）/ ⚠️（本机端口探测） | 测活用通用端点取出口 IP，并单独报告 muse.ai 可达性；浏览器无法扫描本机端口，需手动填地址 |
| 登录态识别 | ✅ | ✅ | 基于 `hatch_sess` Cookie 探测 |
| 账号排序 / 改名 / 头像 / 标签 / 搜索 | ✅ | ✅ | 头像支持文字与图片上传 |
| 主题与网页实时同步 | ✅ | ✅ | 复用 Core `ThemeHelper` 注入脚本 |
| 界面语言 中/英/跟随系统 | ✅ | ✅ | 复用 Core `LanguageHelper` |
| 全局设置 | ✅ | ✅ | 主题/语言/自动审批/任务面板/共享区/插件地址 |
| 自动审批助手 L0–L3 | ✅ | ✅ | 复用 Core `AutoApproveHelper` 注入脚本 |
| 主任务面板 | ✅ | ✅ | 复用 Core `TaskBoardStore` + 注入探针 |
| 加密凭证导入/导出 `.musecred` | ✅ | ✅ | 复用 Core `CredentialArchive`（PBKDF2+AES-GCM） |
| 插件系统 | ✅ | ⚠️ | 保留配置入口；插件沙箱运行需进一步适配 |
| 合并会话 / 联合工作组 | ✅ | ✅ | 并排多会话视图（见“合并账号”）；Core 引擎已随项目保留 |
| 桌面快捷方式 / 系统媒体下载 / F11 全屏 | ✅ | ➖ | 浏览器原生能力替代（书签、浏览器下载、F11） |
| 应用内 GitHub 更新 | ✅ | ➖ | 云端部署由服务端统一升级 |

> ✅ 可用　⚠️ 部分可用/需适配　➖ 由浏览器或部署方式替代

---

## 部署

### 方式一：Docker（推荐）

```bash
cd muse-launcher-web
docker compose up -d --build
# 访问 http://服务器IP:16661
```

数据持久化在宿主 `./data` 目录（账号配置、头像、每账号 Cookie）。

### 方式二：本地 .NET 运行

```bash
# 需先安装 .NET 8 SDK：https://dotnet.microsoft.com/download/dotnet/8.0
./build.sh
dotnet publish/MuseLauncher.Web.dll
# 访问 http://localhost:16661
```

### 配置代理（访问 muse.ai 通常需要）

进入侧栏「工具 → 全局代理」，顶部输入框可直接粘贴**任意节点链接**，点「保存并启动」即可（会同时写入节点池并设为“使用中”）：

| 协议 | 支持范围 | 链接示例 |
|---|---|---|
| `vless` | Reality、ws+tls、grpc、httpupgrade、tcp（`flow=xtls-rprx-vision` 透传） | `vless://uuid@host:443?security=reality&sni=…&pbk=…&sid=…&type=tcp&flow=xtls-rprx-vision#名称` |
| `vmess` | ws+tls、tcp、grpc、h2 | `vmess://<base64(json)>` |
| `ss` / `trojan` / `hysteria2` / `tuic` | SIP002 SS、trojan+ws/grpc、hy2（含 salamander obfs）、tuic | `ss://…`、`trojan://…`、`hysteria2://…`、`tuic://…` |
| `http` / `https` / `socks5` | 原生直连，无需内核 | `socks5://user:pass@host:1080` |

- **测活**：先用稳定端点取出口 IP 与延迟验证链路，再单独探测 muse.ai 可达性（三种结果：正常 / 代理正常但 muse.ai 不可达 / 测活失败）
- **历史记录**：最近 10 条链接以胶囊形式保留，点一下填回输入框
- **代理范围**：
  - `仅本应用`（默认）——只有账号会话（iframe 内的 muse.ai 请求）与节点测活经内核
  - `服务端全局`——订阅拉取等**服务端内部出站**也经内核（相当于原版「全手机 VPN」）
  - 原版「分应用代理」在服务端无对应概念，未实现
- **层级规则**：账号配置里的代理优先 → 账号留空继承全局“使用中”节点 → 都为空则走服务器系统网络；代理变更会自动重建会话
- 代理凭证只保存在服务端 `data/`（`proxy-nodes.json` / `accounts.json`），不进源码与前端静态文件；`data/` 已在 `.gitignore` 中

### 内置代理内核（vless / vmess 等协议必需）

`vless / vmess / ss / trojan / hysteria2 / tuic` 由 **sing-box** 内核落地：程序按节点生成配置，起一个 `mixed 127.0.0.1:1081` 入站，再把它当作 `socks5://127.0.0.1:1081` 交给各账号会话。

内核来源（按优先级）：

1. 环境变量 `MUSEL_SINGBOX` / `SINGBOX_BIN` / `SING_BOX` 指向可执行文件
2. `data/bin/sing-box`（Windows 为 `sing-box.exe`）
3. 系统 `PATH`
4. Docker 镜像内置：`/app/bin/sing-box`（见 `Dockerfile`，构建时可 `--build-arg WITH_SINGBOX=0` 跳过）

界面「全局代理 → 代理内核」右侧的「安装内核」按钮会从 GitHub 最新 release 自动下载对应平台包并解压到 `data/bin/`（受限网络可手动放置文件，或 `docker build --build-arg SINGBOX_URL=<直链>`）。

- 状态区显示：是否安装、版本、运行端口、最近日志尾部（`data/logs/proxy-core.log`）
- 节点切换会自动重启内核加载新配置；进程退出/启动失败会把真实原因（含 sing-box 报错行）显示在弹窗里
- 内核未安装时，vless/vmess 节点会明确报错而不是静默失败；http/https/socks5 节点不受影响

### 节点订阅

「全局代理 → 节点订阅」粘贴订阅地址即可，自动识别四种格式：

| 格式 | 识别方式 | 说明 |
|---|---|---|
| Base64 | 解码后为多行链接 | 机场最常见 |
| 明文链接 | 直接以 `vless://` `vmess://` … 开头多行 | 原始列表 |
| Clash YAML | 含 `proxies:` | 解析 `ws-opts` / `grpc-opts` / `reality-opts` / `tls` / `skip-cert-verify` 等 |
| sing-box JSON | 含 `outbounds` | 解析 `transport` / `tls` / `reality` / `obfs` |

- 每个订阅可「刷新」（重新拉取并保留上次节点用于离线展示）、「导入节点池」（去重后加入全局节点）、删除
- 订阅拉取走服务端出站；范围设为「服务端全局」时可经内核拉取（受限于内核本身连通性）
- 解析失败会回显原因（HTTP 状态码 / 格式无法识别 / 前 5 条跳过原因）

### WebDAV 云同步（多设备同步账号）

侧栏「工具 → 云同步」进入。把账号、登录态 Cookie、头像、代理与全局节点加密后存到任意 WebDAV 网盘，其他设备填相同配置即可拉取，实现多设备账号同步。

**配置步骤**

1. 在云盘（坚果云 / Nextcloud / 自建 WebDAV 等）准备一个可读写的文件，得到完整 URL，例如 `https://dav.example.com/muse/sync.json`
2. 侧栏「工具 → 云同步」填入：WebDAV 地址、用户名、密码（坚果云等需用**应用密码**）、同步密码（至少 8 位）
3. 点「测试连接」确认可读写，再点「保存到配置」
4. **上传**：点「上传到云盘」把本机数据加密后推送
5. **其他设备**：填完全相同的地址 / 用户名密码 / 同步密码，点「从云盘同步」即可拉取

**同步内容**：账号元数据（名称/头像/代理/标签）+ 登录态 Cookie（含 `hatch_sess`）+ 头像图片 + 全局代理节点 + 宏库 + 当前账号。

**安全设计**

- 快照用 `PBKDF2-SHA256(210000) + AES-256-GCM` 本地加密（与凭证导出同级别），云端只存密文，不含任何明文账号名 / Cookie / 代理地址
- **同步密码只在本地使用、绝不上传**；所有设备必须完全一致，遗忘后无法解密云端数据
- WebDAV 账号密码与同步密码保存在服务端 `data/webdav.json`，请妥善保管 `data` 目录
- 传输走 HTTPS（强烈建议）时全程密文；即使网盘服务商也无法读取内容

**同步语义**

- 上传：以本机全量快照覆盖云端文件
- 下载：**按账号名称合并**——同名账号覆盖其登录态与配置，云端独有的账号新增到本地，**本地独有的账号保留**，不删除任何本地账号
- 若设备间对同一账号使用了不同名称，会各自保留为不同账号（按名称匹配是刻意设计，避免账号 ID 跨设备冲突）
- 自动同步：开启后每 30 秒检测本地账号 / 登录态变化并自动上传（适合主力设备），其他设备按需拉取或各自开启

> 提示：多设备同时写入同一云端文件可能后写覆盖先写；建议一台主力设备开启自动上传，其余设备只拉取。

### 程序更新（本地部署）

侧栏「工具 → 程序更新」可查看当前版本 / 提交与 GitHub 仓库最新提交，并一键更新。

- **检查更新**：读取本地 `git HEAD` 与本仓库 `main` 分支最新提交（优先 `api.github.com`，不可达时回退 `git ls-remote`）进行比对；本地有未提交改动时会提示
- **立即更新**（仅支持「源码检出 + 从 `publish` 目录运行」的本地部署）：
  1. `git pull --ff-only origin main` 拉取最新代码
  2. `dotnet publish src/MuseLauncher.Web -c Release -o publish-next` 构建到临时目录
  3. 由分离的更新脚本等待旧进程退出后，用新文件覆盖 `publish/`（保留 `data/` 下的账号、Cookie、内核与配置），再重新启动服务
  4. 页面自动轮询并在服务恢复后刷新
- **Docker 部署**的界面点击更新走宿主机触发器：容器写更新请求文件，宿主机监听脚本执行 `git pull` + 重建容器（一次性安装见 `docs/docker-host-update.md`）；未装监听脚本时请在宿主机手动 `git pull` 后重建镜像
- 需要本机具备 `git`（仓库已配置可访问远程的凭据，例如 `core.sshCommand`）与 .NET 8 SDK

### 反向代理（可选，生产建议加 HTTPS）

用 Nginx 把 16661 暴露到 443：

```nginx
server {
    listen 443 ssl;
    server_name muse.example.com;
    ssl_certificate     /path/fullchain.pem;
    ssl_certificate_key /path/privkey.pem;
    location / {
        proxy_pass http://127.0.0.1:16661;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
    }
}
```

> WebSocket 升级头是必需的（语音/实时聊天依赖）。

---

## 目录结构

```
muse-launcher-web/
├── Dockerfile            # 多阶段构建（SDK 编译 → runtime 运行）
├── docker-compose.yml    # 一键部署，数据卷映射
├── build.sh              # 本地构建验证脚本
├── src/
│   ├── MuseLauncher.Core/      # 从 Windows 版原样复制的平台无关业务核心
│   └── MuseLauncher.Web/
│       ├── Program.cs          # REST API + 反向代理 + WebSocket 转发
│       ├── Services/
│       │   ├── AppState.cs             # 全局状态 / 会话 LRU / 设置
│       │   ├── BrowserSession.cs       # 每账号隔离会话（多域名 Cookie + HttpClient + 代理桥）
│       │   ├── UpstreamProxy.cs        # 多域名白名单映射（主站 + 认证域名）
│       │   ├── CookieFile.cs           # cookies.txt 统一读写（JSON 行，兼容旧 TSV）
│       │   ├── ProxyResponseRewriter.cs# HTML 重写 + 路由桥/功能脚本注入
│       │   ├── FeatureStores.cs        # 全局节点/账号预设/宏库/诊断/合并/proxyctl/WebDAV/内核/订阅 源
│       │   ├── ProxyUri.cs             # vless/vmess/ss/trojan/hy2/tuic/http/socks5 解析 + sing-box 配置生成
│       │   ├── SubscriptionParser.cs   # 订阅解析：Base64 / 明文 / Clash YAML / sing-box JSON
│       │   ├── ProxyCoreService.cs     # 内置内核守护：二进制探测、配置落地、启停、状态、安装
│       │   └── WebDavSyncService.cs    # WebDAV 快照加密/上传/下载合并/自动同步
│       └── wwwroot/                    # Web 前端（无构建步骤，纯静态，含 qrcode.min.js）
```

---

## 1.2.0 登录链路修复

此前网页版只代理 `muse.ai` 一个域名：登录流程的相对重定向落到启动器根路径，跨域重定向（`auth.muse.ai` / Meta / Facebook 等）直接逃出 iframe，Cookie 落在浏览器里、服务端隔离会话拿不到登录态，表现为「登录后无法继续使用」。1.2.0 改为多域名白名单代理并修了一批转发细节：

- **多域名代理**：`/muse/{id}/` 主站 + `/muse/{id}/@/{域名}/` 认证域名（muse/meta/facebook/instagram/google/apple 白名单，白名单外 404 防开放代理）；相对/绝对 `Location`、`Refresh`、`Link` 统一改写；各域名 Cookie 都进账号隔离容器并落盘
- **路由桥**：修绝对地址截断 bug；补 `fetch(Request)`、WebSocket、Worker、ServiceWorker、表单、弹窗拦截；登录弹窗 `postMessage` 来源翻译；Next 路由修复改由服务端注入真实路径，不再靠猜页面文案
- **转发细节**：不转发浏览器 `Accept-Encoding`（zstd 会让页面变乱码）；GET 不带 body、幂等重试恢复；JSON/SSE/媒体流式透传不整包缓冲；启用 WebSocket 中间件且上游连接走账号代理 + 登录 Cookie
- **Cookie 一致性**：落盘 JSON 行与登录态判断/凭证导出/WebDAV 同步统一解析（此前后三者按旧 TSV 读，界面永远显示未登录、导出与同步丢登录态）；落盘改原子写 + 内容不变不写
- **回归测试**：`tests/login-flow/` 模拟主站/auth/Facebook 三域名跑完整登录链（29 + 13 + 1 项），无需真实账号

升级后旧账号数据兼容（cookies.txt 两种格式都能读）。若之前已经登录过但界面显示未登录，刷新页面即可；若登录态本身已丢，重新登录一次即可，之后会正确持久化。

## 已知限制与说明

1. **反向代理的固有维护成本**：muse.ai 是复杂单页应用，且会迭代。本项目在代理层做了 URL 重写、`<base>` 注入、iframe 限制头剥离与功能脚本注入；并额外注入「路由桥」改写页面内根相对与白名单绝对请求（`/_next/*`、`/api/*`、fetch/XHR/WebSocket/EventSource、表单、站内链接、登录弹窗、history 路由），服务端再按 `Referer` 中的 `/muse/{id}`（及 `/@/{域名}`）兜底转发，避免根路径请求落到启动器自身造成脚本 404、按钮无响应，也避免跨域登录跳转逃出服务端会话导致「登录后无法继续使用」。若目标站点调整资源加载方式或加强嵌入限制，可能需要微调 `ProxyResponseRewriter.cs` 的重写规则。这不是一次性集成，而是这类「第三方站点包装器」的共性维护点。
2. **第三方站点连通性**：服务端需能访问 `muse.ai`（国内网络通常需为服务器配置可用出口/代理，可在对应账号里填代理）。本项目的代理测活接口可验证出口可用性。
3. **本机端口探测**：浏览器无法扫描服务器本机 Clash 端口，`探测` 按钮在网页版不可用，请手动填写代理地址；`测活` 功能完整可用。
4. **安全**：请用 HTTPS 部署；凭证导出密码不落盘。服务端持有各账号会话 Cookie，请确保 `data/` 目录权限与备份安全。
5. **合规**：本项目是面向 muse.ai 网页版的个人效率工具，与 Meta / muse.ai 官方无关，请遵守目标站点服务条款与当地法律法规。
6. **proxyctl 节点源是只读集成**：网页版通过面板 API 读取 proxyctl 生成的 S5 地址（`socks_line`），不改动其服务本身。proxyctl 需另行部署（Linux + sing-box，见其源码 README），面板默认只监听 `127.0.0.1:53129`；若与网页版不在同一主机，需为其配置反代/隧道且网页版服务器要能访问到。导入后节点即独立存储于 `data/proxy-nodes.json`，proxyctl 离线不影响已导入节点。
7. **心跳跟随的实现边界**：截图中的“5秒心跳”在网页版实现为「账号配置弹窗打开时，每 5 秒对当前生效代理做一次测活并写入诊断日志」。muse.ai 页面内由站点自身触发的节点切换无法从 iframe 跨源读取，故“自动切换节点后同步选中项”需依赖诊断探测间接反映，不做到原生版 DOM 级同步。
8. **本地编译验证**：`.NET 8 SDK` 已装到工作区 `.dotnet`，`dotnet publish` 零错误零警告通过；前端 `app.js` 通过 Node 语法检查，中英 i18n 各 159 词条全覆盖。云端构建见 `Dockerfile`。
9. **WebDAV 云同步的并发与命名**：同步文件为单文件全量快照，多台设备同时开启自动上传会相互覆盖，建议只让一台主力设备自动上传；账号按**名称**匹配合并（跨设备不依赖本地 ID），若对同一账号改用不同名称会视为两个账号。同步密码遗忘后无法解密云端快照，请务必保管。
10. **多协议代理依赖内核**：`vless / vmess / ss / trojan / hysteria2 / tuic` 需要 sing-box 内核；程序只做「解析 → 生成配置 → 守护进程 → 暴露本地 mixed」，不自己实现各协议握手（Reality 需定制 TLS ClientHello，托管运行时无法自行完成）。内核缺失时会明确报错，`http/https/socks5` 不受影响。
11. **没有 VPN/TUN 与分应用代理**：网页版跑在服务器进程里，只能代理「服务端出站」，无法接管手机全局流量；原版截图里的「全手机 VPN」对应本项目的「服务端全局」，「分应用代理」无对应概念。
12. **代理范围的语义**：`仅本应用` = 账号会话 + 节点测活经内核；`服务端全局` = 订阅拉取等内部出站也经内核。两种范围都不改变浏览器与服务器之间的链路（浏览器直连本站）。
13. **Windows 本机运行与 muse.ai 的 TLS 兼容性**：Windows 上 .NET 默认使用 Schannel 发起 TLS；实测经 SOCKS5 节点访问 `muse.ai` 时，Schannel 的 ClientHello 会被对端直接重置（系统 `curl` 同样失败），而 OpenSSL（Linux/Docker、Python、浏览器）可正常返回 200。**需要接入 muse.ai 时请用 Docker / Linux 部署**（容器内 .NET 走 OpenSSL，不受影响）。对给出的 8 个 SOCKS5 节点用 OpenSSL 实测：除「日本 SoftBank」外其余 7 个均可访问 muse.ai，其中香港 HKBN 3、台湾 HINET 2、台湾 HINET 1 握手最快（约 150–200ms），台湾 CHT 2 明显偏慢。

---

## 来源与致谢

- 上游底座：[seekstars306/muse-launcher-windows](https://github.com/seekstars306/muse-launcher-windows)（`src/MuseLauncher.Core/` 全部代码来自该仓库，未作或仅作必要改动）
- 上游参考：[seekstars306/muse-launcher](https://github.com/seekstars306/muse-launcher)（Android 版）
- 本项目**魔改**部分：`src/MuseLauncher.Web/`（服务端反向代理、多账号会话、代理节点池、宏库/预设/诊断/合并、WebDAV 同步）、`wwwroot/` 前端、`Dockerfile` / `docker-compose.yml`

## License

沿用上游 **MIT License**（见 [LICENSE](LICENSE)）：

- Copyright (c) 2026 **seekstars306**（原始项目）
- 本仓库的魔改与新增部分同样以 MIT 发布

MIT 允许修改、商用与再分发，但**必须保留原始版权声明与许可声明**。本项目已在 `LICENSE` 中保留上游版权行，请勿移除。


## 访问鉴权（1.3.0）

启动器存有全部账号的登录 Cookie，**不要裸露在公网**。1.3.0 起未登录只能看到登录页，
账号列表、代理、设置、WebSocket 全部拦截。两种设置方式：

1. **环境变量（推荐）**：部署时设置 `MUSEL_ADMIN_USER`（默认 `admin`）与
   `MUSEL_ADMIN_PASSWORD`，重启生效；
2. **默认账号**：未设置环境变量时默认账号 `admin`、密码 `admin123`。
   这是公开默认值，**部署后请立刻登录，在「全局设置 → 访问安全」修改账号密码**；
   修改后以 PBKDF2 哈希存 `data/auth.json`（不存明文）。

登录会话为 HttpOnly Cookie（30 天），服务端重启后需重新登录；连续输错 10 次锁定 5 分钟。
退出登录与修改账号密码都在「全局设置 → 访问安全」（环境变量托管时改环境变量）。


## 服务端保活（1.3.3）

保活在服务器端，不靠浏览器页面定时器（切后台会被系统冻结）：

- WebSocket 两段连接（浏览器↔启动器、启动器↔Muse 网关）20 秒协议层 ping 心跳，
  避免中间网关按空闲掐线导致显示「空闲中」；
- 后台服务每 60 秒用每个已登录账号的会话访问主站，保持登录态与智能体环境活跃，
  浏览器关了也继续。间隔可用 `MUSEL_KEEPALIVE_SECONDS` 调整（0 关闭）。
