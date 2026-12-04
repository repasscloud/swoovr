# D395 (owner, Q138) and D550 (#230): Swoovr's own ClamAV image. ClamAV 1.5.4 built from the signed Talos release on a
# pinned Alpine 3.24.4, replacing the Debian-based clamav/clamav image (D336). Same contract as that image, so the stack
# doesn't change: clamd on TCP 3310 and /tmp/clamd.sock, freshclam with NotifyClamd, CLAMD_CONF_* / FRESHCLAM_CONF_*
# settings, and an /init that honours CLAMAV_NO_FRESHCLAMD (the D467 freshness wrapper, swoovr-clamav.sh, execs it).
# Differences: it runs as the unprivileged `clamav` user (UID/GID 1000, the same numbers as the Debian image, so existing
# signature volumes stay readable), has no milter, and the container stops when clamd stops (the restart policy restarts it).
#
# Alpine 3.24 packages ClamAV 1.4.7, so 1.5.4 is built from source exactly as D395 records (`clamav_tag=clamav-1.5.4`).
# Build:   docker build -t swoovr-clamav:local containers/clamav
# Unrar:   kept by default (D550 DEFAULT; D395 left it OPEN). --build-arg CLAMAV_UNRAR=OFF builds without it.

# Alpine 3.24.4 (D395 `alpine_resolved`): the multi-arch index digest, so amd64 (UAT) and arm64 (local Macs) both resolve.
ARG ALPINE=alpine@sha256:93b41ef40b1677fce8fcc64ff4af09daddfacf5040afde618bc46c1e2d1cc7d4

FROM ${ALPINE} AS build
ARG CLAMAV_VERSION=1.5.4
# SHA-256 of clamav-1.5.4.tar.gz from the Talos GitHub release. Its detached signature verified on 4 December 2026 with
# the Talos key 5BAD CA26 65EF 59DC F8A2 3D8B 707F 0DB4 8083 6771 (docs/delivery/supply-chain/swoovr-clamav-1.5.4/README.md).
ARG CLAMAV_SHA256=1af1117a228f1b5bc7fa91a0dabc37848a99e7d25188e9be8043332ce721dfd3
ARG CLAMAV_UNRAR=ON
# The release tarball vendors its Rust crates, so cargo builds offline.
RUN apk add --no-cache \
        bsd-compat-headers bzip2-dev cargo cmake curl curl-dev file g++ json-c-dev libtool libxml2-dev linux-headers \
        make musl-fts-dev ncurses-dev openssl-dev pcre2-dev rust zlib-dev \
    && curl -fsSL -o /tmp/clamav.tar.gz \
        "https://github.com/Cisco-Talos/clamav/releases/download/clamav-${CLAMAV_VERSION}/clamav-${CLAMAV_VERSION}.tar.gz" \
    && echo "${CLAMAV_SHA256}  /tmp/clamav.tar.gz" | sha256sum -c - \
    && mkdir /src && tar -xzf /tmp/clamav.tar.gz -C /src --strip-components=1
WORKDIR /src/build
RUN cmake .. \
        -D CMAKE_BUILD_TYPE=Release \
        -D CMAKE_INSTALL_PREFIX=/usr \
        -D CMAKE_INSTALL_LIBDIR=/usr/lib \
        -D APP_CONFIG_DIRECTORY=/etc/clamav \
        -D DATABASE_DIRECTORY=/var/lib/clamav \
        -D ENABLE_CLAMONACC=OFF \
        -D ENABLE_EXAMPLES=OFF \
        -D ENABLE_MILTER=OFF \
        -D ENABLE_MAN_PAGES=OFF \
        -D ENABLE_STATIC_LIB=OFF \
        -D ENABLE_JSON_SHARED=ON \
        -D ENABLE_TESTS=OFF \
        -D ENABLE_UNRAR="${CLAMAV_UNRAR}" \
    && make -j"$(nproc)" \
    && make DESTDIR=/clamav install \
    && rm -rf /clamav/usr/lib/pkgconfig /clamav/usr/lib/*.a /clamav/usr/include /clamav/usr/bin/clamav-config \
    # The settings the Debian image shipped (the stack relies on them); CLAMD_CONF_* / FRESHCLAM_CONF_* add to these.
    # No User/DatabaseOwner switching: everything already runs as `clamav`.
    && sed -e 's|^\(Example\)|# \1|' \
           -e 's|^#\{0,1\}\(LocalSocket\) .*|\1 /tmp/clamd.sock|' \
           -e 's|^#\{0,1\}\(TCPSocket\) .*|\1 3310|' \
           -e 's|^#\{0,1\}\(LogTime\).*|\1 yes|' \
           -e 's|^#\{0,1\}\(Foreground\) .*|\1 yes|' \
           /clamav/etc/clamav/clamd.conf.sample > /clamav/etc/clamav/clamd.conf.base \
    && sed -e 's|^\(Example\)|# \1|' \
           -e 's|^#\{0,1\}\(NotifyClamd\).*|\1 /etc/clamav/clamd.conf|' \
           -e 's|^#\{0,1\}\(ScriptedUpdates\).*|\1 yes|' \
           -e 's|^#\{0,1\}\(Foreground\) .*|\1 yes|' \
           /clamav/etc/clamav/freshclam.conf.sample > /clamav/etc/clamav/freshclam.conf.base \
    && rm -f /clamav/etc/clamav/*.sample

FROM ${ALPINE}
LABEL org.opencontainers.image.title="swoovr-clamav" \
      org.opencontainers.image.description="ClamAV 1.5.4 on Alpine 3.24.4 for Swoovr (D395, D550)" \
      org.opencontainers.image.version="1.5.4" \
      org.opencontainers.image.licenses="GPL-2.0-only" \
      org.opencontainers.image.source="https://github.com/repasscloud/swoovr"
ENV TZ=Etc/UTC
# Runtime libraries only: no compiler, no curl binary, no package cache. libcurl is freshclam's HTTPS client.
# `apk upgrade` first: the pinned base predates fixes the 3.24 branch has since shipped (OpenSSL, BusyBox, zlib), and a
# scanner that opens untrusted files should carry them. Rebuild to pick up new fixes; the SBOM records the exact versions.
RUN apk upgrade --no-cache \
    && apk add --no-cache fts json-c libbz2 libcurl libstdc++ libxml2 ncurses-libs pcre2 zlib \
    && addgroup -S -g 1000 clamav \
    && adduser -S -D -H -u 1000 -G clamav -h /var/lib/clamav -s /sbin/nologin clamav
COPY --from=build /clamav/ /
COPY --chmod=0755 init.sh /init
COPY --chmod=0755 clamdcheck.sh /usr/local/bin/clamdcheck.sh
# D467: the freshness wrapper is part of the image as well as bind-mounted by the compose files, so the image works alone.
COPY --chmod=0755 swoovr-clamav.sh /opt/swoovr/swoovr-clamav.sh
# Writable by `clamav` only where it must write: the generated configuration, the socket/run directory, the signature
# database (0700, as in the Debian image) and the freshness marker directory. A new named volume copies these owners.
RUN install -d -o clamav -g clamav -m 0755 /etc/clamav /run/clamav /var/lib/swoovr-freshness \
    && install -d -o clamav -g clamav -m 0700 /var/lib/clamav \
    && chown clamav:clamav /etc/clamav \
    && clamscan --version
USER 1000:1000
EXPOSE 3310
# The first start downloads about 300 MB of signatures before clamd listens, hence the long start period.
HEALTHCHECK --interval=30s --timeout=10s --start-period=10m --retries=3 CMD ["/usr/local/bin/clamdcheck.sh"]
ENTRYPOINT ["/init"]
