# Sound Monitor

A system that uses sound to find where something is happening: a gunshot, a chainsaw, a vehicle. Several sensors hear the same sound, and the location is computed from the differences in arrival time. It works for any site: poaching, illegal logging, urban gunfire, guarding a facility. **For now everything is a simulation; there are no real sensors yet.**

    dotnet run -c Release --project src/SoundMonitor.Web --launch-profile http   # http://localhost:5400
    dotnet test tests/SoundMonitor.Tests -c Release

- `/` control room: map, playing sounds, alarms · `/teams` alarms on a phone · `/plan` how many sensors for what accuracy · `/sites` new sites, urgency of sounds, teams · `/recordings` processing real recordings
- `Synth` makes the audio for each sensor, `Detector` does what the sensor would do, `Locator` computes the location, `Planner` chooses the layout and measures the error.
- Sites are stored in `src/SoundMonitor.Web/storage/sites`. Alarms are kept in memory only.

## Field recordings
The `/recordings` page processes real recordings (`Core/Field`). Each trial is a folder in `src/SoundMonitor.Web/storage/trials`:
- `recorders.csv` (recorder;lat;lon;array) and `sources.csv` (no;kind;start;duration_s;lat;lon;temperature;graded)
- `S1`, `S2`… with WAV recordings exported by AudioMoth GPS Sync App (`YYYYMMDD_HHMMSS_SYNC.WAV`, the name is in UTC)
- The result goes to `result.csv`. The true location from the log is used only for grading, never to compute the location.
- The grading limits come from the field trial plan (`docs/`) and do not change after the measurement.
- The tool has not been tried on a real recording yet. The format follows the manufacturer's source code.

## Rules
- For gunshots the audio stays on the sensor; only the time, type and level are sent. For chainsaws and vehicles the server requests a 14 s clip (about 110 kB) from every sensor and compares them (`Correlator`), so a mobile or Wi-Fi connection is needed. A clip may contain speech: keep it only until the location is computed.
- If two distant places are almost equally possible, no location is shown, only the sensor that heard it loudest.
- Firecrackers and unknown sounds are not dismissed by default, because they may be gunshots.

## Limitations
- Sound levels, losses and noise for each type of surroundings are assumptions that must be measured in the field.
- Buildings and the echo between them are not included, so the numbers for urban areas are too good.
- Type recognition uses rules checked on artificial sound, not a model trained on recordings.
- How similar a chainsaw sounds at distant sensors is an assumption, and it affects the result the most. The vehicle does not move in the simulation, and even so its place is rarely found: 7 of 440 with the 20 sensors of the example site.
- There is no user login. Do not expose the app to the internet.
- Relief: SRTM 30 m through the public service opentopodata.org (up to 1000 requests a day; one site uses 103). The service sees the site's coordinates.

## Public site
`site/` is the landing page with the demo video, published at https://srdjan-ethernal.github.io/sound-monitor/ from the repository `sound-monitor`. After committing a change in `site/`:

    git subtree push --prefix site site main
