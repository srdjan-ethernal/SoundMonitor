# Sound Monitor

A system that uses sound to find where something is happening: a gunshot, a chainsaw, a vehicle. Several sensors hear the same sound, and the location is computed from the differences in arrival time. It works for any site: poaching, illegal logging, urban gunfire, guarding a facility. **For now everything is a simulation; there are no real sensors yet.**

    dotnet run -c Release --project src/SoundMonitor.Web --launch-profile http   # http://localhost:5400
    dotnet test tests/SoundMonitor.Tests -c Release

- `/` control room: map, playing sounds, alarms · `/teams` alarms on a phone · `/advice` what to do first, where to patrol, which sensor is deaf · `/plan` how many sensors for what accuracy · `/sites` new sites, urgency of sounds, teams · `/recordings` processing real recordings
- `Synth` makes the audio for each sensor, `Detector` does what the sensor would do, `Locator` computes the location, `Planner` chooses the layout and measures the error.
- Sites are stored in `src/SoundMonitor.Web/storage/sites`. Alarms and the teams' answers are in `storage/history`, one file per site, the latest 2000.

## Field recordings
The `/recordings` page processes real recordings (`Core/Field`). Each trial is a folder in `src/SoundMonitor.Web/storage/trials`:
- `recorders.csv` (recorder;lat;lon;array) and `sources.csv` (no;kind;start;duration_s;lat;lon;temperature;graded)
- `S1`, `S2`… with WAV recordings exported by AudioMoth GPS Sync App (`YYYYMMDD_HHMMSS_SYNC.WAV`, the name is in UTC)
- The result goes to `result.csv`. The true location from the log is used only for grading, never to compute the location.
- The grading limits come from the field trial plan (`docs/`) and do not change after the measurement.
- The tool has not been tried on a real recording yet. The format follows the manufacturer's source code.

### Second opinion and speech
Google's ready-made [YAMNet](https://github.com/tensorflow/models/tree/master/research/audioset/yamnet) model (Apache 2.0) runs on your computer through ONNX Runtime. No audio leaves it, and nothing is trained. The model is not in the repository: press **Download sound model** on the `/recordings` page (16 MB, from [this ONNX copy](https://huggingface.co/audiomagic/yamnet-onnx); the checksum is verified).

- **Second opinion:** the page joins what the model hears with what the rules recognised, for chainsaws. It also marks a gunshot or firecrackers as "maybe an animal" when it clearly hears an animal and no bang. It does not change the location or the grade, and it hides nothing. The live simulation does not use it, because the model does not recognise computer-made chainsaws.
- **What was heard:** goes through everything that was recorded, without the log, and lists each sound with its time, kind, location and how sure it is. The same engine in the same place is one entry. The list is saved in `heard.csv`. If there is a log, it is used only to check how many logged sounds were found.
- **Checking the list:** every sound can be played, and you can answer what it really was. The page counts how often each kind and rating was right, and offers next a sound from the group with the fewest answers. The answers are saved in `answers.csv` as examples. Nothing is trained on them, and they do not change the list.
- **Report for the owner:** a Word document (`report.docx`) in plain words. It separates what was reliably heard from what still has to be checked, lists the places where a chainsaw was heard more than once, and says what the recordings cannot tell. What a person heard goes before what the program recognised.
- **Speech:** **Find speech** lists the parts that sound like a voice. After you confirm, they are overwritten with silence in the files, for good. Processing then skips those times. Parts inside a logged sound are not selected, because a chainsaw is easily mistaken for speech.

Measured on 100 real clips from the ESC-10 part of [ESC-50](https://github.com/karolpiczak/ESC-50) (CC BY), recorded close up:

| | Rules | YAMNet |
|---|---|---|
| Chainsaws recognised, of 40 | 34 | 31 |
| Helicopters, rain and dogs taken for a chainsaw, of 60 | 23 | 0 |
| Chainsaws in equally loud rain, of 40 | 9 | 15 |

Joined, on the clips that the rules called a chainsaw. Light noise was added again, so the rules took 22 other sounds for a chainsaw this time, not 23:

| Together | Meaning | Real chainsaws | Other sounds |
|---|---|---|---|
| Confirmed | both hear a chainsaw | 26 | 0 |
| Unsure | the model hears only some engine | 9 | 14 |
| Doubtful | the model hears no engine | 0 | 8 |

The rules missed 5 chainsaws, and the model heard all 5 ("maybe a chainsaw"). It heard one in none of the 60 other clips. In louder rain (down to 5 dB) no real chainsaw was marked doubtful either.

**What was heard** was tried on three made-up nights of 47 minutes with five recorders. The chainsaws, helicopters, rain and dogs were real clips, placed in simulated noise without echoes. It found 35 of 36 chainsaws, each within 22 m, and confirmed 18 of them. Of the 54 other sounds, 18 entries said chainsaw: 13 unsure, 5 doubtful, none confirmed. Barking was taken for firecrackers or a gunshot 14 times, and 11 of those entries are marked "maybe an animal". No helicopter or rain is. One night took about a minute to process. Expect less in a real forest.

**Maybe an animal:** 20 real clips of dogs at three noise levels gave 51 clips that the rules called a gunshot or firecrackers, and 49 of them are marked. So are 2 of 22 such helicopter clips and none of 15 rain clips. Of 86 computer-made shots and firecrackers none is marked, not even the 33 with a dog barking right after. The limits were chosen on these same clips, and real gunshots were not tried, so listen to a marked sound before you dismiss it.

The model's limit for a chainsaw was chosen on these same clips, so expect less on new ones. Gunshots and distant chainsaws were not measured. Speech was tried with 16 computer-made sentences: 97% or more was covered when it was at least as loud as the noise, and 79 to 91% when it was 5 dB quieter. 7 of 20 dogs and 4 of 40 chainsaws were taken for speech. **Speech can be missed, so do not treat a cleaned recording as free of voices.**

## Advice
The `/advice` page learns from what teams answer (`Core/Learning`). It works on this computer and sends nothing out.
- `Incidents` joins alarms that probably belong to the same people. `Judge` estimates the chance that an alarm is real from earlier answers to similar ones: same type, nearby, at a similar hour.
- `Patrols` finds places and hours where something repeats on at least three days. `SensorHealth` finds sensors that don't hear what they should, from the loudness at the others.
- Both `Judge` and `Patrols` are checked on the past, using only what was known before each alarm, and the page shows the result.
- Advice orders and explains. It never hides an alarm or changes its urgency, and an urgent alarm always comes first.
- These are statistics, not a trained model. Answers are kept as labelled examples, without audio, and nothing is trained on them yet.
- It has been tried only on made-up history, where people come back to the same places on purpose, so real numbers will be lower. In six such histories it told real from false in 273 of 309 alarms (187 from the type of sound alone), patrols would have been near 114 of 178 alarms (2 to 3 by chance), and the deaf sensor was found in all six, 3 to 14 days after it went deaf. No good sensor was blamed on any day.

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
