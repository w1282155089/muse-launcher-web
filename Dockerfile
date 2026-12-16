# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY src/MuseLauncher.Core/MuseLauncher.Core.csproj src/MuseLauncher.Core/
COPY src/MuseLauncher.Web/MuseLauncher.Web.csproj src/MuseLauncher.Web/
RUN dotnet restore src/MuseLauncher.Web/MuseLauncher.Web.csproj

COPY src/MuseLauncher.Core/ src/MuseLauncher.Core/
COPY src/MuseLauncher.Web/ src/MuseLauncher.Web/
RUN dotnet publish src/MuseLauncher.Web/MuseLauncher.Web.csproj \
    -c Release -o /app/publish --no-restore

# ---------- 内置代理内核 sing-box（可选；vless / vmess 等协议需要）----------
# 跳过：docker build --build-arg WITH_SINGBOX=0
# 指定版本包：docker build --build-arg SINGBOX_URL=https://…/sing-box-x.y.z-linux-amd64.tar.gz
FROM debian:12-slim AS core
ARG WITH_SINGBOX=1
ARG SINGBOX_URL=""
RUN set -eux; \
    mkdir -p /out; \
    if [ "$WITH_SINGBOX" = "1" ]; then \
      apt-get update >/dev/null && apt-get install -y --no-install-recommends curl ca-certificates tar >/dev/null; \
      arch="$(dpkg --print-architecture)"; \
      url="$SINGBOX_URL"; \
      if [ -z "$url" ]; then \
        url="$(curl -fsSL https://api.github.com/repos/SagerNet/sing-box/releases/latest \
              | grep -o "https://[^\"]*linux-${arch}\.tar\.gz" | head -1 || true)"; \
      fi; \
      echo "sing-box url: $url"; \
      if [ -n "$url" ]; then \
        curl -fsSL -o /tmp/sb.tar.gz "$url"; \
        mkdir -p /tmp/sb && tar -xzf /tmp/sb.tar.gz -C /tmp/sb; \
        find /tmp/sb -type f -name sing-box -exec cp {} /out/sing-box \; ; \
        chmod +x /out/sing-box; \
        /out/sing-box version || true; \
      else \
        echo "WARN: 未取到 sing-box 包，镜像不含内核；可在界面“安装内核”或挂载 data/bin/sing-box"; \
      fi; \
    fi

# ---------- runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
ARG SOURCE_COMMIT=""
WORKDIR /app
ENV MUSEL_BUILD_COMMIT=$SOURCE_COMMIT
ENV ASPNETCORE_URLS=http://0.0.0.0:16661 \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=0 \
    MUSEL_SINGBOX=/app/bin/sing-box

COPY --from=build /app/publish .
COPY --from=core /out/ /app/bin/
RUN mkdir -p /app/data/profiles /app/data/avatars && \
    chown -R app:app /app/data /app/bin

EXPOSE 16661
VOLUME ["/app/data"]

ENTRYPOINT ["dotnet", "MuseLauncher.Web.dll"]
