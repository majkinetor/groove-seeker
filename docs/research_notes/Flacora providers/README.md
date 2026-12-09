# Flacora download providers

Analysis of how [Flacora](https://github.com/spotbye/Flacora) gets audio from providers, made on 2026-12-08 to see what Groove Seeker could adopt.

## How Flacora is built

Flacora itself does not download from any service. All service work is done by **extensions**: separate executables (written in Rust, shipped without source) that the app runs with `{url}` and `{output}` filled in. An extension reports progress back on stdout as lines of the form `@flacora {"event":...}`.

Extensions are distributed as `.fext` packages:

- Layout: `FEXT\x01` + 12-byte nonce + AES-256-GCM ciphertext (16-byte tag at the end).
- Key: the ASCII string `Flacora extension package key v1` (in Flacora's `store.rs`); AAD is `FEXT\x01`.
- Plaintext: a zip with `extension.json` and `bin/<platform>/` binaries for Windows, Linux and macOS.

The analysis below comes from decrypting all 26 packages and reading the URLs and strings in the binaries. That shows which endpoints each extension uses, not every request detail.

## Two kinds of extension

**Metadata and link resolvers** (`tidal-web`, `qobuz-web`, `deezer-web`, `amazon-web`, `spotify-web`, `apple-web`, `ytmusic-web`) share one codebase. They read track information from public endpoints and pages, such as `api.deezer.com/track/isrc:`, the Spotify web token page and its `pathfinder` API, `embed.tidal.com` and `api.music.amazon.com/v2/search`. Odesli (song.link) and squigly translate a link from one service to the others. None of them download audio.

**Downloaders** all go through a third-party site. None uses its own streaming account.

## Download providers

Each provider below is an unofficial website or API run by an unknown third party. Behind it is a real paid streaming account (Tidal, Qobuz, Deezer or Amazon) that the operator shares: you ask the site for a track, and it streams the lossless file to you from that account. Such sites appear and disappear often, are frequently behind Cloudflare, and break whenever the service bans the account.

| Extension | Source service | What it is | How Flacora uses it |
|---|---|---|---|
| **odskyler** ("Rhythmax") | Tidal | A small Tidal proxy on Cloudflare Workers (`odskyler.workers.dev`, `hifi.odskyler.com`). It returns Tidal's own stream manifests. | Gets a token from `auth.odskyler.workers.dev/token`, then a manifest from `hifi.odskyler.com/manifests`, then downloads the segments itself. Supports `lossless` and `hires` quality and falls back to CD FLAC. Gives up on DRM-protected manifests. The country comes from `FLACORA_TIDAL_COUNTRY`. Plain HTTP, no browser. |
| **monochrome** | Tidal | Monochrome is an open-source Tidal web player that runs on public "hifi" API instances. `tracks.monochrome.st` is one of them. It is the same family as the Hifi and Monochrome providers Groove Seeker had before. | Calls `/search/tracks` and `/track/` through a headless Chromium (CloakBrowser, over DevTools), probably to get through Cloudflare. Can resume interrupted downloads. |
| **loudl** | Tidal | `loudl.top`, a web downloader site for Tidal links. | Calls its `/api/download`. |
| **lucida** | Qobuz, Tidal, Deezer, Amazon and others | `lucida.to` is a long-running and popular multi-service downloader site: paste a link and get the file. It has a queue and is often slow or rate-limited. | Calls `/api/load`, `/api/fetch/request/` and `/download` through CloakBrowser. |
| **doubledouble** | Amazon Music and others | `doubledouble.top`, a downloader site in the same style as lucida, with US and EU servers and a captcha. | Solves the captcha (`/captcha/config`) through CloakBrowser. |
| **flacdownloader** | Qobuz, Tidal, Deezer | `flacdownloader.com`, a site that downloads lossless files from a pasted link. | Calls `/api/qobuz/track?url=…` with a Googlebot User-Agent, likely to get past bot protection. |
| **zarz** | Tidal, Qobuz, Deezer, Amazon | `api.zarz.moe`, an API that fronts several services. | Calls `/v2`. |
| **jumo-dl** | Qobuz, Amazon | A downloader web app hosted on Cloudflare Pages (`jumo-dl.pages.dev`). | Uses the site's backend. |
| **cyan-dl** | Qobuz, Amazon | Another Cloudflare Pages downloader (`cyan-dl.pages.dev`). | Uses the site's backend. |
| **deemixer**, **deemixweb** | Deezer | Built on deemix, a well-known open-source Deezer downloader. It needs a Deezer account cookie (ARL), and FLAC needs a paid account. | Uses `api.deezer.com` for metadata and Deezer's CDN (`dzcdn`) for the encrypted audio, which is then decrypted locally. |

## Conclusion for Groove Seeker

The odskyler model is the cleanest one to adopt:

1. Get a token from the worker.
2. Ask for a Tidal manifest.
3. Download the segments directly.

It needs no browser and is close to the Hifi/Monochrome provider Groove Seeker removed earlier.

Every other downloader depends on a scraped proxy site, and several need a headless browser to get through Cloudflare or a captcha. Deemix is the stable alternative, but it needs the user's own Deezer account.

## How big is their library

None of these providers has a library of its own. Each one streams from a real account on the service behind it, so what you can get is the **whole catalog of that service**, limited to the account's country. A track that is region-locked or missing on the service is missing on the proxy too.

Approximate catalog sizes, from the services' public claims (these change often, so check the current figures):

| Service | Catalog | Hi-Res |
|---|---|---|
| Tidal | ~110M tracks | Hi-Res FLAC for part of it |
| Qobuz | ~100M tracks | Strong Hi-Res (24-bit) coverage |
| Deezer | ~120M tracks | CD FLAC only, no Hi-Res |
| Amazon Music | ~100M tracks | Hi-Res for part of it |

What this means for Groove Seeker:

- **Mainstream releases:** these sources cover most of them.
- **Rare material** (old regional records, vinyl-only releases, bootlegs): these are often missing from all four services. Soulseek is still the better source for that kind of music, including the Yugoslav and Brazilian tracks in the current lists.
- **Measuring coverage:** the real figure for our music is the match rate. Run our tracklists through a metadata resolver such as Deezer's ISRC lookup or Tidal search and count how many tracks are found.
