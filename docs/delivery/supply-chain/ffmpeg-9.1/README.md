# ffmpeg supply-chain record (D525, Q208, #449)

This is the static ffmpeg binary that re-encodes voice introductions inside the API image. The owner's answer to Q208 (208.4 A) puts it in the API image, not in a separate service. GitHub Actions minutes are off, so this record was made locally and committed in place of build artifacts. Regenerate it whenever the pin in `containers/Dockerfile` changes.

| Item | Value |
| --- | --- |
| Image (index digest, pinned in `containers/Dockerfile`, stage `ffmpeg-image`) | `mwader/static-ffmpeg:9.1@sha256:dd09509d8c2152bfa601c8c20e3dd166bde906d37951b9f7e8bbd922267f5ac9` |
| Source | Docker Hub `mwader/static-ffmpeg` (built from the public build recipe at github.com/wader/static-ffmpeg), tag `9.1` |
| Version (from `ffmpeg -version`) | ffmpeg 9.1, built with gcc 15.2.0 (Alpine 15.2.0), `--enable-gpl --enable-version3`, static-pie |
| Platform manifests | linux/amd64 `sha256:b032f619b2850d533329f07e7c2e21019bbfdb3ae520015bbeb612c53792356f`, linux/arm64 `sha256:8c330f366e04329913c0a96defa2dd72b968ac6e568ea28c194c91e6b74a596d` ([`index-manifest.json`](index-manifest.json)) |
| `/ffmpeg` SHA-256, amd64 (checked by `sha256sum -c` in the build) | `59ff2bef3f3ccf42e30bba9af2f460e922783fe5cf615072a245566664962379` |
| `/ffmpeg` SHA-256, arm64 (checked by `sha256sum -c` in the build) | `d4ef1923c9b5dde48c7124576dbc6b2f3e54cb9348f9a8e9dea70a730613e3b4` |
| Installed at | `/usr/local/bin/ffmpeg` in the `api` stage only, mode 0555. ffprobe is not copied. |
| Recorded | 3 December 2026, with `docker buildx imagetools inspect --raw`, `docker run … -version` and `sha256sum` of the extracted binary |

## Licence

The build enables GPL and version 3 code, so the binary is under **GPL-3.0-or-later**. Some of its bundled libraries have their own compatible licences (LGPL, BSD, MIT and similar).

- The binary is used unmodified, as a separate program run with an argument list. Swoovr code is not linked to it.
- Today it ships only in Swoovr's own API image, which runs on Swoovr's servers. That is internal use, so the image is not passed to anyone else.
- **Gap (OPEN):** if the API image is ever published or given to a third party, the GPL's source-offer duties apply to this binary. In that case, record the matching source (the static-ffmpeg recipe at this tag and its upstream tarballs) or a written offer.

## How it runs (D525)

`FfmpegAudioProcessor` (`src/Swoovr.Infrastructure/Media/AudioProcessor.cs`) runs it with these limits:

- **No shell:** an argument list, `UseShellExecute=false` and a cleared environment.
- **Isolation:** a private 0700 temporary folder, deleted afterwards.
- **Time limit:** default 20 s, then the process tree is killed.
- **Memory limit:** a working-set watchdog (default 512 MB) plus `-max_alloc` at a quarter of that.
- **No network:** `-protocol_whitelist file`, so it reads only the local input file.
- **Input:** one demuxer, chosen from the uploaded bytes (`-format_whitelist`), and audio decoders only (`-codec_whitelist aac,aac_fixed,mp3,mp3float,opus,libopus,vorbis,libvorbis`).
- **Output:**
  - first audio track only, cut at 30.5 s so a longer clip is detected;
  - `-map_metadata -1 -map_chapters -1` and bitexact flags, so no tags, cover art or encoder name are kept;
  - `loudnorm`, AAC-LC mono 44.1 kHz at 64 kb/s, `+faststart` MP4.

Without the binary, the API answers `voice-unavailable` (503) and stores nothing.

## Gaps

- **No SBOM or vulnerability scan for this image.** It is a single static binary with no package database, so syft and grype find nothing to list. The bundled library versions are only in the build recipe at the tag.
- **No publisher signatures checked.** The image has no attestations, and the pin is the digest plus the binary's own SHA-256.
- **Network-capable code is still in the binary** (for example librtmp and the TLS protocols). Only the whitelist keeps it from being used. The container itself has normal network access because the API needs it.
