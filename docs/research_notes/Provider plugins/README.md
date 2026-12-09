# Provider plugins plan

Plan (2026-12-09) for searching more sources than Soulseek, based on the [Flacora providers analysis](../Flacora%20providers/README.md). One interface, a few stable providers, and no change after download.

## Overview

```mermaid
flowchart LR
    MB[MusicBrainz<br/>recording + ISRC] --> B[Candidate broker]
    B --> S[Soulseek]
    B --> Q[Qobuz]
    B --> D[Deezer]
    B --> T[Tidal]
    B -.-> H[Hifi instances]
    S & Q & D & T & H --> DL[Downloads folder]
    DL --> V[Existing pipeline:<br/>identity, fingerprint,<br/>spectrum, quality comparison]
```

- **Metadata** comes from MusicBrainz only, as today. No link translators or per-service resolvers.
- **Providers** all implement one `IProvider`; a dashed line means off by default.
- **Everything after download** stays as it is.

## Providers

Most stable first: open source, many users, years of use. Sources with a record of breaking are left out.

| Order | Provider | Access | Lossless | Hi-Res |
|---|---|---|---|---|
| 1 | Soulseek | Own account (existing) | Varies | Varies |
| 2 | Qobuz | Own subscription ([qobuz-dl](https://github.com/vitiko98/qobuz-dl) approach) | ✓ | ✓ |
| 3 | Deezer | Own ARL, paid plan (deemix approach) | ✓ | — |
| 4 | Tidal | Own subscription | ✓ | Part |
| 5 | Hifi instances | Public, no account ([hifi-api](https://github.com/binimum/hifi-api)) | ✓ | Part |

Not adopted: odskyler (closed, single operator), lucida, doubledouble, flacdownloader, loudl, zarz, jumo-dl and cyan-dl (closed sites; several need captcha solving or bot-protection bypass, which Groove Seeker won't do), Spotify, Apple, Amazon and YouTube Music (no lossless route).

> [!NOTE]
> Downloading through a subscription breaks the service's terms; the risk falls on that account.

## Search

```mermaid
flowchart TD
    A[Recording] --> P[Search all enabled providers in parallel<br/>ISRC first, then artist + title]
    P --> R[Take the best match from each provider]
    R --> F[Fill the rest of N by match score,<br/>quality, provider order]
    F --> D[Download + decoded-audio identity]
    D --> C{N distinct<br/>or budget used?}
    C -- no --> F
    C -- yes --> E[Done]
```

- One copy from each provider makes sources comparable in the quality view.
- Same master from two catalogs counts once toward N, as identical audio does today.
- A provider that fails, or answers with a captcha or challenge, is skipped for the session and logged.

## Design

```csharp
interface IProvider
{
    string Id { get; }
    IAsyncEnumerable<Candidate> SearchAsync(InputRecording recording, CancellationToken ct);
    Task DownloadAsync(Candidate candidate, string destination, CancellationToken ct);
}
```

- `SearchCandidate` becomes provider-neutral: provider, an opaque `SourceRef`, advertised format, `MatchScore`, `Evidence`.
- Providers are classes in the main assembly; no external plugin loading yet.
- Settings per provider: enabled, order, credentials (stored like the Soulseek account), and instance list for Hifi.

## Build order

```mermaid
flowchart LR
    s1[1. Soulseek behind IProvider] --> s2[2. Parallel search,<br/>one per provider] --> s3[3. Qobuz] --> s4[4. Deezer] --> s5[5. Tidal, then Hifi] --> s6[6. Measure ISRC<br/>coverage per provider]
```

Step 1 changes no behaviour; the existing checks must pass.

## Open questions

- Which subscriptions are available for testing?
- Does the one-per-provider copy count toward N, or come on top of it?
- Hi-Res by default, or CD quality to save space?
