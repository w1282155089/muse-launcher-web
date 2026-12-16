#!/usr/bin/env bash
# 一键安装宿主机更新监听服务（systemd）。在仓库根目录执行：
#   sudo bash scripts/install-host-updater.sh
# 自动把当前仓库路径与调用用户写进 unit，无需手动改路径。
set -euo pipefail

REPO="$(cd "$(dirname "$0")/.." && pwd)"
RUN_USER="${SUDO_USER:-$(id -un)}"
UNIT=/etc/systemd/system/muse-launcher-host-update.service

if [ "$(id -u)" -ne 0 ]; then
  echo "请用 sudo 执行：sudo bash scripts/install-host-updater.sh" >&2; exit 1
fi
if ! command -v systemctl >/dev/null 2>&1; then
  echo "未检测到 systemd。可改用 nohup 前台运行：nohup bash $REPO/scripts/host-update-watcher.sh >/dev/null 2>&1 &" >&2; exit 1
fi

cat > "$UNIT" <<EOF
[Unit]
Description=Muse Launcher Web host update watcher (docker)
After=docker.service network-online.target
Wants=network-online.target

[Service]
Type=simple
User=$RUN_USER
WorkingDirectory=$REPO
ExecStart=/usr/bin/env bash $REPO/scripts/host-update-watcher.sh
Restart=always
RestartSec=5

[Install]
WantedBy=multi-user.target
EOF

systemctl daemon-reload
systemctl enable --now muse-launcher-host-update
echo "已安装并启动：仓库 $REPO，运行用户 $RUN_USER"
systemctl --no-pager --lines=5 status muse-launcher-host-update || true
