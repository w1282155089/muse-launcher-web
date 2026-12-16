#!/usr/bin/env bash
# Muse Launcher Web — Docker 宿主机更新监听脚本
#
# 界面点「立即更新」时，容器往共享 data 目录写 update-request.json；
# 本脚本在宿主机轮询该文件，执行固定动作：git pull + docker compose up -d --build。
# 请求文件内容不会被当作命令执行（只读取存在性），无需把 docker.sock 挂进容器。
#
# 用法（在仓库根目录）：
#   bash scripts/host-update-watcher.sh            # 前台运行（测试）
#   正式部署见 scripts/systemd/ 下的 unit 与 docs/docker-host-update.md
# 环境变量：
#   MUSEL_REPO        仓库目录（默认脚本所在目录的上一级）
#   MUSEL_DATA_DIR    data 目录（默认 $MUSEL_REPO/data，须与 compose 卷映射一致）
#   MUSEL_POLL_SECONDS 轮询间隔秒（默认 3）
set -u

REPO="${MUSEL_REPO:-$(cd "$(dirname "$0")/.." && pwd)}"
DATA_DIR="${MUSEL_DATA_DIR:-$REPO/data}"
POLL="${MUSEL_POLL_SECONDS:-3}"
REQ="$DATA_DIR/update-request.json"
RESULT="$DATA_DIR/update-result.json"
LOG_DIR="$DATA_DIR/logs"
LOG="$LOG_DIR/host-update.log"

mkdir -p "$DATA_DIR" "$LOG_DIR"
log() { echo "[$(date '+%Y-%m-%d %H:%M:%S')] $*" | tee -a "$LOG"; }

compose() {
  if docker compose version >/dev/null 2>&1; then docker compose "$@";
  elif command -v docker-compose >/dev/null 2>&1; then docker-compose "$@";
  else echo "未找到 docker compose" >&2; return 127; fi
}

write_result() { # ok message
  printf '{"ok":%s,"message":"%s","finishedAt":"%s","commit":"%s"}\n' \
    "$1" "$2" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$(git -C "$REPO" rev-parse HEAD 2>/dev/null || echo '')" \
    > "$RESULT.tmp" && mv "$RESULT.tmp" "$RESULT"
}

record_commit() {
  git -C "$REPO" rev-parse HEAD > "$DATA_DIR/build-commit.txt" 2>/dev/null || true
}

do_update() {
  log "收到更新请求，开始更新（仓库：$REPO）"
  cd "$REPO" || { write_result false "仓库目录不存在"; return 1; }
  if ! git pull --ff-only origin main >>"$LOG" 2>&1; then
    log "git pull 失败"; write_result false "git pull 失败，详见 data/logs/host-update.log"; return 1
  fi
  export SOURCE_COMMIT="$(git rev-parse HEAD)"
  if ! compose up -d --build >>"$LOG" 2>&1; then
    log "docker compose up -d --build 失败"; write_result false "容器重建失败，详见 data/logs/host-update.log"; return 1
  fi
  record_commit
  log "更新完成，当前提交 $SOURCE_COMMIT"
  write_result true "更新完成"
}

record_commit
log "宿主机更新监听启动：repo=$REPO data=$DATA_DIR poll=${POLL}s"
while true; do
  if [ -f "$REQ" ]; then
    # 原子领取请求，避免重复执行
    if mv "$REQ" "$REQ.processing" 2>/dev/null; then
      do_update || true
      rm -f "$REQ.processing"
    fi
  fi
  sleep "$POLL"
done
