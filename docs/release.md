# Release and testing

## Releasing

Push a `v*` tag (for example `v0.2.0`). The release workflow runs the checks on each platform, publishes self-contained single-file builds, smoke-tests them, and creates a GitHub release with one zip per platform:

| Platform    | Runner         |
| ----------- | -------------- |
| `win-x64`   | windows-latest |
| `linux-x64` | ubuntu-latest  |
| `osx-x64`   | macos-15-intel |
| `osx-arm64` | macos-latest   |

The tag sets the version shown at the bottom of the web interface.

## Automated checks

`dotnet run --project tests/GrooveSeeker.Checks` runs on every push on Linux, Windows and macOS, with ffmpeg and fpcalc installed by `.github/actions/audio-tools`. They use generated audio and fake HTTP only: parsing, ranking, archive safety, alignment, loudness, defect events, crackle rate, replacement policy, metadata transfer and Undo.

The release smoke test runs the published executable: `--help`, `spectrum` on a generated FLAC, and `serve` answering on its port.

## Manual checks before a release

Soulseek, Spotify, YouTube, MusicBrainz and AcoustID depend on accounts, peers and network, so they are not in CI. Before tagging, on one machine:

1. Start the release build, open the interface, set the root folder.
2. Import a small folder or playlist; search and download one recording.
3. Open **Quality & listen**, analyse, play and switch copies.
4. Replace one copy and Undo it.
5. File a sample and remove it again.
