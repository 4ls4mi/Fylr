Windows-only smoke test for adapter filtering, Network Connections aliases, saved navigation modes, external-player arguments and inline playback cleanup.

Run `dotnet run --project tests/MediaNetworkSmoke -c Release -- C:\path\sample.mp4`.

The media argument is optional. With a supported video, the test hosts playback offscreen, verifies playback advances while muted, and checks cleanup. It uses the visual-test preferences guard and does not change system adapters or shell associations or launch an external player.
