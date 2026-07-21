# BASS native runtime requirement

`HyPlayer.Playback.Bass` uses the MIT-licensed ManagedBass wrapper. The native
BASS library is distributed separately by Un4seen and is not included in the
ManagedBass NuGet package.

For Linux, place the architecture-appropriate `libbass.so` in the application
output directory or another native-library search path before starting
HyPlayer. A missing or incompatible native library is reported as an explicit
playback initialization error.

FLAC decoding is provided by the separate BASS FLAC add-on. Install the
architecture-appropriate `libbassflac.so` (for example, the `libbassflac`
package on Arch Linux) in a system library path or beside `libbass.so`.
`BassPlayer` loads the add-on automatically when it is available; MP3 playback
does not depend on it.

The Stage 2 backend currently implements speed changes through the base BASS
frequency attribute, which changes pitch. Pitch-preserving tempo control needs
the separately distributed BASS_FX native add-on and remains a Stage 3 item.
