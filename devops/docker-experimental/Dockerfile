FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/ src/
COPY modules/ObjectDetectionYOLOv5Net/ modules/ObjectDetectionYOLOv5Net/
RUN dotnet publish src/server/Server.csproj -c Release -o /out/server
RUN dotnet publish modules/ObjectDetectionYOLOv5Net/ObjectDetectionYOLOv5Net.csproj -c Release -p:GpuType=CPU -o /out/module/bin

COPY devops/docker-experimental/collect-runtime-notices.sh devops/docker-experimental/runtime-license-packages.tsv /source/license-review/
RUN sh /source/license-review/collect-runtime-notices.sh "${NUGET_PACKAGES:-$HOME/.nuget/packages}" /source/license-review/runtime-license-packages.tsv /out/nuget-licenses

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# Refresh the installed util-linux package family using the configured Ubuntu repositories.
# Keep inference-related NuGet dependencies unchanged during this OS security update.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libfontconfig1 libfreetype6 curl procps \
    && apt-get install -y --only-upgrade --no-install-recommends bsdutils libblkid1 libmount1 libsmartcols1 libuuid1 mount util-linux \
    && dpkg-query -W bsdutils libblkid1 libmount1 libsmartcols1 libuuid1 mount util-linux \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app/server
COPY LICENCE.md THIRD-PARTY-NOTICES.md /app/licenses/
COPY --from=build /out/nuget-licenses/ /app/licenses/nuget/
COPY modules/ObjectDetectionYOLOv5Net/LICENSE /app/licenses/YOLOv5Net-LICENSE
COPY --from=build /out/server/ /app/server/
COPY --from=build /out/module/bin/ /app/preinstalled-modules/ObjectDetectionYOLOv5Net/bin/
COPY modules/ObjectDetectionYOLOv5Net/modulesettings.json /app/preinstalled-modules/ObjectDetectionYOLOv5Net/modulesettings.json
COPY modules/ObjectDetectionYOLOv5Net/appsettings.json /app/preinstalled-modules/ObjectDetectionYOLOv5Net/appsettings.json
COPY modules/ObjectDetectionYOLOv5Net/explore.html /app/preinstalled-modules/ObjectDetectionYOLOv5Net/explore.html
COPY src/scripts/ /app/scripts/
COPY devops/docker-experimental/module-settings.json /app/preinstalled-modules/ObjectDetectionYOLOv5Net/modulesettings.docker.json
RUN mkdir -p /app/modules /app/preinstalled-modules/ObjectDetectionYOLOv5Net/assets /app/preinstalled-modules/ObjectDetectionYOLOv5Net/custom-models /etc/codeproject/ai
ENV CPAI_PORT=32168 \
    ServerOptions__AllowInternetAccess=false \
    ServerOptions__DisableLegacyPort=true \
    ModuleOptions__InstallInitialModules=false \
    MeshOptions__Enable=false
# Embed build metadata in the static dashboard without requiring Docker socket access.
ARG LV_VERSION=0.1.0-dev
ARG LV_BUILD_CHANNEL=preview
ARG LV_BUILD_REVISION=unknown
ARG LV_BUILD_DATE=unknown
RUN set -eu; \
    printf '%s\n' "$LV_VERSION" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+(-[A-Za-z0-9.-]+)?$'; \
    printf '%s\n' "$LV_BUILD_REVISION" | grep -Eq '^(unknown|[0-9a-f]{40})$'; \
    printf '%s\n' "$LV_BUILD_DATE" | grep -Eq '^(unknown|[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z)$'; \
    case "$LV_BUILD_CHANNEL" in \
      preview) channel='Development preview' ;; \
      nightly) channel='Nightly build' ;; \
      beta) channel='Beta release' ;; \
      stable) channel='Stable release' ;; \
      *) echo "Unsupported LocalVision build channel" >&2; exit 1 ;; \
    esac; \
    if [ "$LV_BUILD_REVISION" = unknown ]; then short_revision='unknown revision'; else short_revision="$(printf '%.7s' "$LV_BUILD_REVISION")"; fi; \
    for page in wwwroot/index.html wwwroot/explorer.html; do \
      grep -Fq '0.1.0-dev · Development preview · unknown revision' "$page"; \
      sed -i "s|0.1.0-dev · Development preview · unknown revision|$LV_VERSION · $channel · $short_revision|g" "$page"; \
    done; \
    sed -i \
      -e "s|id=\"lv-build-version\">0.1.0-dev<|id=\"lv-build-version\">$LV_VERSION<|" \
      -e "s|id=\"lv-build-channel\">Development preview<|id=\"lv-build-channel\">$channel<|" \
      -e "s|id=\"lv-build-revision\"><code>unknown<|id=\"lv-build-revision\"><code>$LV_BUILD_REVISION<|" \
      -e "s|id=\"lv-build-date\">unknown<|id=\"lv-build-date\">$LV_BUILD_DATE<|" \
      wwwroot/index.html
EXPOSE 32168
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s CMD curl -fsS http://127.0.0.1:32168/ || exit 1
ENTRYPOINT ["dotnet", "CodeProject.AI.Server.dll"]
