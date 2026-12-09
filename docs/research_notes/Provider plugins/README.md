# Provider plugins plan

Plan (2026-12-09) for searching more sources than Soulseek, based on the [Flacora providers analysis](../Flacora%20providers/README.md). Two kinds of provider, a few stable ones of each, and no change after download.

## Overview

```mermaid
flowchart LR
    F[File tags] --> R[Recording<br/>artist, title, duration,<br/>ISRC, MBID]
    MB[MusicBrainz] --> R
    PL[Playlists] --> R
    R --> M[Metadata providers]
    M -->|service track IDs| D[Download providers]
    R -->|artist + title| S[Soulseek]
    D --> DL[Downloads folder]
    S --> DL
    DL --> V[Existing pipeline:<br/>identity, fingerprint,<br/>spectrum, quality comparison]
```

- **Recording sources** already exist: file tags (`scan`), MusicBrainz (`import-mb`, `import-isrc`) and playlists (`import-spotify`). They fill the same `InputRecording`.
- **Metadata providers** turn a recording into track IDs on Tidal, Qobuz and Deezer. They read public catalog data only and download nothing.
- **Download providers** are proxies that fetch a track by its service ID. Groove Seeker never downloads from Tidal, Qobuz or Deezer itself.
- **Soulseek** needs no IDs: it searches by text, as today.
- **Everything after download** stays as it is.

## Metadata providers

The recording comes from file tags, MusicBrainz or a playlist, as today. When it has an MBID but no ISRC, MusicBrainz adds the ISRCs. Metadata providers only add service IDs.

```mermaid
flowchart LR
    I[ISRC] --> DZ[Deezer public API]
    I --> TS[Tidal search<br/>via Hifi instance]
    I --> QS[Qobuz search<br/>via Qobuz instance]
    T[Artist + title] -.->|no ISRC or no hit| DZ & TS & QS
    DZ & TS & QS --> ID[Service track IDs<br/>+ advertised format]
```

| Order | Provider | Lookup | Account |
|---|---|---|---|
| 1 | MusicBrainz | MBID → ISRCs, when the input has none | — |
| 2 | Deezer public API | ISRC → Deezer track | — |
| 3 | Tidal search | ISRC or text → Tidal track, via the same Hifi instances | — |
| 4 | Qobuz search | ISRC or text → Qobuz track, via the same Qobuz instances | — |

- An ISRC hit is an exact catalog match; a text hit is scored with the existing `CandidateRanker` rules.
- One service ID can point to the others: a Deezer hit gives an ISRC to try on Tidal and Qobuz.
- No Odesli or Spotify, Apple, Amazon and YouTube Music resolvers: ISRCs from tags, MusicBrainz or Spotify playlists cover the same need.

## Download providers

Most stable first: open source, many users, years of use. Sources with a record of breaking are left out.

```mermaid
flowchart LR
    SL[Soulseek] --> P[Peers]
    H[Hifi instances] -.-> TI[(Tidal account<br/>shared by operator)]
    Q[Qobuz-DL / SquidWTF<br/>instances] -.-> QO[(Qobuz account<br/>shared by operator)]
    DM[deemix route] -.-> DE[(Your own<br/>Deezer account)]
```

| Order | Provider | Service | Account | Hi-Res |
|---|---|---|---|---|
| 1 | Soulseek | Peers | Own (existing) | Varies |
| 2 | Hifi instances ([hifi-api](https://github.com/binimum/hifi-api), [Monochrome](https://github.com/monochrome-music/monochrome)) | Tidal | Operator's | Part |
| 3 | Qobuz-DL / SquidWTF instances ([Qobuz-DL](https://github.com/QobuzDL/Qobuz-DL)) | Qobuz | Operator's | ✓ |
| 4 | deemix route | Deezer | Own ARL, paid plan | — |

- Instance lists come from settings, so a dead instance is replaced without a release.
- Not adopted: odskyler (closed, single operator), lucida, doubledouble, flacdownloader, loudl, zarz, jumo-dl and cyan-dl (closed sites; several need captcha solving or bot-protection bypass, which Groove Seeker won't do).

> [!NOTE]
> Proxies stream from accounts their operators share, against the services' terms. Instances come and go when an account is banned.

## Search

```mermaid
flowchart TD
    A[Recording] --> M[Metadata providers:<br/>service IDs]
    A --> S[Soulseek text search]
    M --> C[Candidates: one per service ID<br/>and download provider]
    S --> C
    C --> R[Take the best match from each provider]
    R --> F[Fill the rest of N by match score,<br/>quality, provider order]
    F --> D[Download + decoded-audio identity]
    D --> E{N distinct<br/>or budget used?}
    E -- no --> F
    E -- yes --> X[Done]
```

- One copy from each provider makes sources comparable in the quality view.
- The same master from two services counts once toward N, as identical audio does today.
- A provider that fails, or answers with a captcha or challenge, is skipped for the session and logged.

## Design

```csharp
interface IMetadataProvider
{
    string Id { get; }
    Task<ServiceTrack[]> ResolveAsync(InputRecording recording, CancellationToken ct);
}

interface IDownloadProvider
{
    string Id { get; }
    IAsyncEnumerable<Candidate> SearchAsync(InputRecording recording, ServiceTrack[] tracks, CancellationToken ct);
    Task DownloadAsync(Candidate candidate, string destination, CancellationToken ct);
}
```

- `ServiceTrack` is a service, a track ID, how it was matched (ISRC or text) and the advertised format.
- `SearchCandidate` becomes provider-neutral: provider, an opaque `SourceRef`, advertised format, `MatchScore`, `Evidence`.
- Providers are classes in the main assembly; no external plugin loading yet.
- Settings per provider: enabled, order, credentials (stored like the Soulseek account), instance list.

## Build order

```mermaid
flowchart LR
    s1[1. Soulseek behind<br/>IDownloadProvider] --> s2[2. Metadata providers:<br/>Deezer, Tidal, Qobuz IDs] --> s3[3. Hifi download] --> s4[4. Qobuz download] --> s5[5. deemix route] --> s6[6. Measure ID<br/>coverage per service]
```

Step 1 changes no behaviour; the existing checks must pass. Step 2 can ship alone: it shows how much of a tracklist each service has before anything is downloaded.

## Open questions

- Does the one-per-provider copy count toward N, or come on top of it?
- Hi-Res by default, or CD quality to save space?
- Keep the deemix route, which needs your own paid Deezer account, or proxies only?
