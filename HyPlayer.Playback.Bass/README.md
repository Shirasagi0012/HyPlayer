# BASS native runtime requirement

`HyPlayer.Playback.Bass` uses the MIT-licensed ManagedBass wrapper. The native
BASS library is distributed separately by Un4seen and is not included in the
ManagedBass NuGet package.

For Linux, the main application project copies the architecture-appropriate
native files from the repository's `basslib` directory into the application
output and publish directories. `dotnet run` uses the x86_64 files; a Linux
RID such as `linux-arm64`, `linux-arm`, or `linux-x86` selects the matching
directory. A missing or incompatible native library is reported as an explicit
playback initialization error.

FLAC, AAC, and APE decoding is provided by separate BASS add-ons. `BassPlayer`
loads the bundled `libbassflac.so`, `libbass_aac.so`, and `libbassape.so` by
absolute path when they are present, and retains a system-library fallback for
platforms where the files are not bundled. MP3 playback does not depend on
these add-ons.

`libbass_fx.so` and `libbassmix.so` are also copied for the selected Linux
architecture, but they are non-plugin add-ons and are not passed to
`Bass.PluginLoad`. The current Stage 2 player does not call their APIs.

The Stage 2 backend currently implements speed changes through the base BASS
frequency attribute, which changes pitch. Pitch-preserving tempo control needs
the separately distributed BASS_FX native add-on and remains a Stage 3 item.
