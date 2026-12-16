# Docker 部署的界面点击更新（宿主机触发器）

容器内没有源码与 SDK，也不能重建自己；把 `docker.sock` 挂进容器又等于把宿主机
root 权限交给公网可达的服务。因此采用触发器方案：

```
界面点「立即更新」
  → 容器写 data/update-request.json（共享卷）
  → 宿主机监听脚本发现请求
  → git pull --ff-only origin main
  → docker compose up -d --build（带 SOURCE_COMMIT 构建参数）
  → 新容器启动，页面自动重连并校验提交号
```

请求文件内容不会被当作命令执行，宿主机只做上面这一组固定动作。

## 启用步骤（宿主机，一次性）

1. 确认 `docker-compose.yml` 里已设置 `MUSEL_HOST_UPDATE: "1"`（仓库默认已开），
   且 `./data:/app/data` 卷映射保持不变。重新 `docker compose up -d --build` 使其生效。
2. 安装监听脚本为 systemd 服务（把路径改成你的仓库实际路径）：

   ```bash
   sudo cp scripts/systemd/muse-launcher-host-update.service /etc/systemd/system/
   sudo systemctl daemon-reload
   sudo systemctl enable --now muse-launcher-host-update
   systemctl status muse-launcher-host-update
   ```

   没有 systemd 时也可以用 tmux/screen/nohup 前台跑：
   `nohup bash scripts/host-update-watcher.sh >/dev/null 2>&1 &`
3. 回到界面「全局设置 → 程序更新」，有新版时「立即更新」按钮即可点击。
   更新约 1–3 分钟，期间页面会短暂断开，完成后自动刷新。

## 说明与排查

- 监听日志：`data/logs/host-update.log`；最近一次结果：`data/update-result.json`。
- 当前运行提交由构建参数 `SOURCE_COMMIT` 或 `data/build-commit.txt` 告知容器，
  用于判断是否有新版；监听脚本每次启动与更新后都会刷新该文件。
- 按钮仍不可点：检查容器环境变量 `MUSEL_HOST_UPDATE=1` 是否生效
  （`docker compose exec muse-launcher env | grep MUSEL`），以及监听服务是否在跑。
- 宿主机仓库有未提交改动时 `git pull --ff-only` 会失败并记录在日志里，
  处理掉本地改动后重新点更新即可。
