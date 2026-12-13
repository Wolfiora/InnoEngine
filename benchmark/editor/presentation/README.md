# macOS Game View and Player presentation probe

Use a dedicated macOS 15+ desktop with a 1× 60 Hz main display, Screen Recording
and Accessibility access. The observer records the **whole display**, focuses
the given app, clicks the supplied display point and posts A key edges. Keep
other windows and notifications clear. This measures synthetic HID posting to
WindowServer presentation. Hardware scanout and physical key travel are outside
the measurement.

## Prepare an isolated workload

Run from the engine root with a matching SDK and macOS arm64 toolchain.
Use one engine revision and Release configuration throughout. Keep the
scratch directory and support packs outside the project.

```sh
root=$PWD
probe=$root/benchmark/editor/presentation
scratch=$(mktemp -d)
sdk=$(command -v dotnet)
game=$scratch/Game
mkdir -p "$game/Assets"
cp "$probe/DisplayProbe.cs.txt" "$game/Assets/DisplayProbe.cs"
cp "$probe/DisplayPipeline.cs.txt" "$game/Assets/DisplayPipeline.cs"
swiftc -O -parse-as-library "$probe/observe.swift" -o "$scratch/observe"
dotnet build entry/InnoEngine.Editor -c Release -m:1 -nr:false
editor=$root/entry/InnoEngine.Editor/bin/Release/net10.0/InnoEngine.Editor
build() {
    dotnet run -c Release --project entry/InnoEngine.Build -- "$@" --engine-root "$root" --dotnet "$sdk"
}
build support-pack --target macos-arm64 --output "$root/artifacts/support-packs"
"$editor" "$game" &
```

Find the scratch project with `"$editor" sessions list`. Use
`"$editor" attach --session "$session" --stdio` and send one JSON request
per line. Discover `{"operation":"actions"}` and `{"operation":"queries"}`,
then describe each action, e.g. `{"operation":"describe","action":"editor/save"}`.
Check for Succeeded after each request. Create one empty scene, save it and
record its asset path and persistent ID.

```jsonl
{"operation":"execute","action":"scene/create-scene"}
{"operation":"execute","action":"editor/save"}
{"operation":"query","query":"scene/assets"}
```

Close the Editor, then build the standalone Player with this scene as the
sole startup scene. Keep this build for the comparison before editing any code.

```sh
build game --tools-target macos-arm64 --target macos-arm64 --project "$game" \
    --support-packs "$root/artifacts/support-packs" --output "$scratch/Published"
DISPLAY_PROBE_TRACE="$scratch/play.model.csv" "$editor" "$game" &
editor_pid=$!
```

## Capture one pair

Attach to the new session and rediscover the contracts. Check `scene/scenes`
and load the saved asset via `scene/load-scene-asset` and its `openTarget`
if needed. Select Game View, execute `play-mode/enter` and check
`play-mode/state` for advancing frames and a nonzero output generation.
Let the blue animation settle. Set `x` and `y` to a point inside the image,
in pixels from the top left of the main display. Keep the layout fixed.

```sh
"$scratch/observe" "$editor_pid" "$x" "$y" 30 "$scratch/play.mp4" \
    "$game/Assets/DisplayProbe.cs" > "$scratch/play.csv"
```

The final argument changes the green revision channel in the scratch script
after the key sequence. Allow the observer to finish. Check diagnostics,
exit Play, close the Editor, and inspect the viewport rows in
`play.model.csv`. Run the built Player directly from its deployment directory,
with `DISPLAY_PROBE_TRACE="$scratch/player.model.csv"`. Resize the window until
the last viewport row agrees with Play in **both** dimensions. Wait for a stable
blue animation, set the Player process ID and its interior coordinates, then run

```sh
"$scratch/observe" "$player_pid" "$x" "$y" 30 "$scratch/player.mp4" > "$scratch/player.csv"
python3 "$probe/measure.py" "$scratch/player" "$scratch/play" > "$scratch/result.json"
python3 -B -m unittest discover -s "$probe"
```

Preserve both movies, CSVs and model traces together with the result, engine
SHA, scene identity, OS, GPU, display configuration and any failed runs. Use
fresh prefixes and restore the original scratch script for each new pair.

## Interpret the traces

The observer records nanoseconds on the Mach clock. A key edge ends at the
first matching red-channel change. Blue cycles every 32 rendered frames.
Gaps measure distinct observed pixels, so missed captures or a repeated marker
can enlarge a gap. The analyzer sorts by display time, rejects missing responses,
and reports nearest-rank p95 separately for down and up. Compare each Play p95
minus its Player p95 to 1000/60 ms.

Compare the last old to first new visible revision gap with 16.7 ms. The maximum
gap during the edit and write-start to first visible change include different
parts of reload. A model handoff, when both processes report it, spans the last
old and first new render-model builds using Stopwatch timestamps. Inspect any
invalid switch frames in the movie. Each run supplies one switch observation.
