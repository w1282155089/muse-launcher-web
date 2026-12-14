#!/usr/bin/env bash
# 本地构建脚本（需已安装 .NET 8 SDK）。仅用于本地验证；云端部署推荐 Docker。
set -euo pipefail
cd "$(dirname "$0")"
dotnet restore src/MuseLauncher.Web/MuseLauncher.Web.csproj
dotnet build  src/MuseLauncher.Web/MuseLauncher.Web.csproj -c Release --no-restore
dotnet publish src/MuseLauncher.Web/MuseLauncher.Web.csproj -c Release -o publish --no-restore
echo "构建完成：publish/  （运行：dotnet publish/MuseLauncher.Web.dll）"
