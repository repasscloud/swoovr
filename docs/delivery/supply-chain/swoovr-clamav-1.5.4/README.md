# Swoovr ClamAV image supply-chain record (D395, D550, #230)

Evidence for Swoovr's own scanner image, built from [`containers/clamav/Dockerfile`](../../../../containers/clamav/Dockerfile). It replaces the Debian-based `clamav/clamav@sha256:c21aa18c…` ([its record](../clamav-c21aa18cc0a3/README.md)). GitHub Actions minutes are off, so this evidence comes from a **local arm64 build** (4 December 2026). The publishing workflow (commented out and parked at `containers/clamav/clamav-image.workflow.yml` until the owner enables it, D557) builds amd64 and arm64, scans them again and attaches its own SBOM and provenance. Add that run's files next to these when the image is published.

| Item | Value |
| --- | --- |
| Image (local) | `swoovr-clamav:local`, image ID `sha256:c258168211d3… (the build the local platform ran)`, linux/arm64, 37.3 MB compressed content (130 MB on disk; the Debian image is 569 MB) |
| Base | `alpine@sha256:93b41ef40b1677fce8fcc64ff4af09daddfacf5040afde618bc46c1e2d1cc7d4` (Alpine 3.24.4, multi-arch index; D395 `alpine_resolved`), then `apk upgrade` from the 3.24 branch |
| Engine | ClamAV 1.5.4 (`clamscan --version`), built from source |
| Source | `https://github.com/Cisco-Talos/clamav/releases/download/clamav-1.5.4/clamav-1.5.4.tar.gz`, SHA-256 `1af1117a228f1b5bc7fa91a0dabc37848a99e7d25188e9be8043332ce721dfd3` (checked by the Dockerfile) |
| Source signature | `clamav-1.5.4.tar.gz.sig`: **Good signature** from "Talos (Talos, Cisco Systems Inc.) <research@sourcefire.com>", key `5BAD CA26 65EF 59DC F8A2 3D8B 707F 0DB4 8083 6771` (`gpg --verify`, 4 December 2026). The key came from `keyserver.ubuntu.com` and isn't cross-certified, so this proves the tarball matches what that key signed, not who holds the key. |
| Build options | As Cisco's Alpine Dockerfile (the build the owner scanned for D395), minus milter, tests and man pages: `ENABLE_MILTER=OFF`, `ENABLE_TESTS=OFF`, `ENABLE_UNRAR=ON` (build argument `CLAMAV_UNRAR`) |
| User | `clamav`, UID/GID 1000 (no root at run time) |
| Tools | syft 1.57.2 (SBOMs), grype 0.122.1 (vulnerabilities), trivy 0.76.2 (vulnerabilities, licences) |

## Files

- `sbom-arm64.cdx.json`, `sbom-arm64.spdx.json`: CycloneDX and SPDX SBOMs (39 entries: the image and the Alpine packages).
- `vulnerabilities-grype-arm64.json`, `vulnerabilities-trivy-arm64.json`: known-vulnerability matches.
- `licences-arm64.json`: Trivy's licence inventory of the Alpine packages.

## Results

**Known vulnerabilities: 0 Critical, 0 High.**

| Scanner | Critical | High | Medium | Low |
| --- | --- | --- | --- | --- |
| Trivy | 0 | 0 | 0 | 0 |
| Grype | 0 | 0 | 3 | 0 |

The three Grype Medium matches are one issue, CVE-2025-60876, in BusyBox 1.37.0-r32 (`busybox`, `busybox-binsh`, `ssl_client`): its `wget` applet. No fixed Alpine package exists yet. Nothing in the image uses BusyBox `wget`: freshclam downloads with libcurl. BusyBox stays because it provides `/bin/sh`, which the entrypoint and the D467 freshness script need.

The first build, before `apk upgrade` was added, had 10 High findings (OpenSSL 3.5.9, BusyBox r31, zlib 1.3.2), all fixed in the 3.24 branch. This is why the image upgrades its base packages at build time. **Rebuild regularly** (the workflow fails on any fixable Critical or High), and record each published digest here.

**Not in the SBOMs** (built from source, so the scanners can't see them; recorded by hand):
- **ClamAV 1.5.4** (`libclamav`, `libfreshclam`, `libclammspack`, `clamd`, `clamscan`, `clamdscan`, `freshclam`, `sigtool`, `clambc`, `clamsubmit`, `clamconf`, `clamdtop`): GPL-2.0. Swoovr runs the image as an internal service. Publishing it to a public registry is distribution, so the corresponding source (the signed Talos tarball above and `containers/clamav/`) must stay available, which it is.
- **ClamAV's Rust components**, statically linked into `libclamav` from the crates vendored in the release tarball. Their versions are in the tarball's `Cargo.lock`.
- **UnRAR** (`libclamunrar`, `libclamunrar_iface`): the separate UnRAR licence, not the GPL. It may be used and redistributed unmodified, but not used to re-create the RAR compression algorithm. Swoovr doesn't modify it. Kept by D550 (DEFAULT) so RAR attachments are still scanned. `--build-arg CLAMAV_UNRAR=OFF` removes it; RAR files are then scanned only as opaque files.

**Licences of the Alpine packages** (Trivy): GPL-2.0-only (BusyBox, apk-tools, baselayout, scanelf), GPL-2.0-or-later / LGPL (libgcc, libstdc++, libidn2, libunistring, xz-libs, zstd-libs), LGPL-3.0-or-later (libidn2, libunistring), MIT (musl, json-c, libxml2, c-ares, nghttp2, brotli, libpsl, ca-certificates), Apache-2.0 (OpenSSL), BSD (musl-fts, pcre2, zstd, musl-utils), X11 (ncurses), MPL-2.0 (CA bundle), curl, zlib, bzip2, 0BSD/public domain (xz). None unknown. All are used unmodified.

## Runtime checks (local, 4 December 2026)

Run with the UAT settings (`CLAMD_CONF_*`, `FRESHCLAM_CHECKS=12`), the D467 wrapper as entrypoint, `--cap-drop ALL`, `no-new-privileges`, and a copy of the local signature database:
- `id` → `uid=1000(clamav) gid=1000(clamav)`. `clamd --version` → `ClamAV 1.5.4/28200/…`. The generated `clamd.conf` holds every `CLAMD_CONF_*` value once, also after a restart.
- `clamdscan --stream` on the EICAR test string → `Eicar-Test-Signature FOUND`; on a plain text file → `OK`. `zPING` on TCP 3310 → `PONG`. Docker health: `healthy`.
- Freshness (D467): the wrapper's first check wrote `.swoovr-last-check` (`checked_at`, `daily=28200`, `result=ok`), owned by UID 1000, mode 0644. freshclam runs as `clamav` with `--user=clamav` unchanged.
- `docker stop` → stopped in 2 s with exit code 0 (the entrypoint passes SIGTERM to clamd).
- **Full local platform** (`./scripts/local-platform.sh up --fresh --yes`, which builds the image): `clamav` healthy as UID 1000; it downloaded the signatures into a new volume, and the first freshness marker was written. `/health/attachments` answered `healthy` with signatures `fresh` (daily 28200). Admin → Overview → Image processing said *Working normally*, Malware scanner *Answering*, Malware signatures *Up to date*.
- **Upload scanning:** `node tests/local-platform/image-processing.browser.cjs` passed. A member's EICAR "photo" was refused (422) by the API's scan, and clamd logged `instream(127.0.0.1@…): Eicar-Test-Signature FOUND`. A clean synthetic photo was screened and approved.

## Gaps

- **amd64** (what UAT runs) was not built or scanned locally. The workflow builds and scans it before publishing.
- **Not published:** no GHCR package, digest, registry SBOM/provenance or GitHub attestation yet (owner action; [UAT-OPERATIONS-SOP.md](../../UAT-OPERATIONS-SOP.md), "Switching UAT to the Swoovr ClamAV image").
- **Read-only root filesystem** isn't set: the entrypoint writes `/etc/clamav/*.conf` at start. It could move to a tmpfs later.
- Alpine packages come from the 3.24 branch at build time, so two builds can differ. The SBOM of each published build is the record.
