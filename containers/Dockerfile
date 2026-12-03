# Build only the portable host selected by the target; mobile apps are built separately (Flutter, D520).
FROM mcr.microsoft.com/dotnet/sdk:10.0.400@sha256:4beef5b8919dcaa2dc924233bd069257e883cc7a061e09088a97d152d6a48510 AS source
WORKDIR /source
COPY global.json Directory.Build.props ./
COPY src/ ./src/

FROM source AS api-publish
RUN dotnet publish src/Swoovr.Api -c Release -o /publish -p:NuGetAudit=false

FROM source AS web-publish
RUN dotnet publish src/Swoovr.Web -c Release -o /publish -p:NuGetAudit=false

# D525 (Q208, #449): the pinned static ffmpeg that re-encodes voice introductions inside the API (owner, 1 December 2026: in
# the API image, not a separate service). Pinned by image digest and the binary's own SHA-256 per platform; version, source
# and licence: docs/delivery/supply-chain/ffmpeg-9.1/README.md. Regenerate both when the pin changes.
FROM mwader/static-ffmpeg:9.1@sha256:dd09509d8c2152bfa601c8c20e3dd166bde906d37951b9f7e8bbd922267f5ac9 AS ffmpeg-image

FROM mcr.microsoft.com/dotnet/sdk:10.0.400@sha256:4beef5b8919dcaa2dc924233bd069257e883cc7a061e09088a97d152d6a48510 AS ffmpeg
ARG TARGETARCH
COPY --from=ffmpeg-image /ffmpeg /ffmpeg
RUN case "$TARGETARCH" in \
      amd64) expected=59ff2bef3f3ccf42e30bba9af2f460e922783fe5cf615072a245566664962379 ;; \
      arm64) expected=d4ef1923c9b5dde48c7124576dbc6b2f3e54cb9348f9a8e9dea70a730613e3b4 ;; \
      *) echo "No pinned ffmpeg checksum for $TARGETARCH" >&2; exit 1 ;; \
    esac \
    && echo "$expected  /ffmpeg" | sha256sum -c -

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:d5633778c754e89a386882eddf8dbee6942447a8a4b8267c19cf1e1158d0b0ac AS runtime
# System.Net.Security.Native loads this SONAME during Npgsql GSS probing (Q92).
RUN apt-get update && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
USER $APP_UID
EXPOSE 8080

FROM runtime AS api
COPY --from=ffmpeg --chmod=0555 /ffmpeg /usr/local/bin/ffmpeg
COPY --from=api-publish /publish .
ENTRYPOINT ["dotnet", "Swoovr.Api.dll"]

FROM runtime AS web
COPY --from=web-publish /publish .
ENTRYPOINT ["dotnet", "Swoovr.Web.dll"]
