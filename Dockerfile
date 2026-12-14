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

# ---------- runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://0.0.0.0:16661 \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=0

COPY --from=build /app/publish .
RUN mkdir -p /app/data/profiles /app/data/avatars && \
    chown -R app:app /app/data

EXPOSE 16661
VOLUME ["/app/data"]

ENTRYPOINT ["dotnet", "MuseLauncher.Web.dll"]
