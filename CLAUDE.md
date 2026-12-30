# ScreenWatcher

Small Windows app (C# WinForms, .NET 10 LTS, dark Thai UI, no tray icon; X exits) that watches the
"ACE Online Kaze" game window, raises events (death, game dropped) and sends them to the user's own
Discord bot (Discord.Net, runs inside the app).

## Rules
- Reply in English.
- The app must stay strictly **read-only** toward the game: OS window enumeration and window/screen
  capture only. No input simulation, no DLL injection, no memory reading, no hooks into the game
  process. The game runs an anti-cheat ("KAZE Guard"). If capture is blocked, stop and report;
  never work around it.
  **Single exception (owner's decision, 2026-12-30; the game staff confirmed input automation is
  allowed): the three owner-only, opt-in modes in `src/ScreenWatcher/GunSwap`** (gun swap, auto ใบฟ้า, auto
  บัพมอน 300 ตัว) may send mouse/keyboard
  events with SendInput. Nothing else may, and the rest of the rule holds there too (no injection,
  memory reading or hooks). They may switch the foreground window to the game just for an action and
  give it back (owner's decision, 2026-12-31; `GunSwap/GameWindow.cs`), never always-on-top. They exist only with the owner flag file, are off at every
  start, share one action queue, and their input code stays in `GunInput.cs`. Never extend it without the owner's explicit word.
- Keep CPU and RAM minimal (1 poll/second, reuse buffers, no per-tick allocations of frames).
- Test only what a task touches. No full build matrix, no publish.
- Never release or delete anything without the owner's explicit word. Pushing to origin main
  follows the GitHub upload rule below.

## Layout
- `src/ScreenWatcher/detectors.json`: every detector threshold and region (single source of truth;
  the tests load the same file).
- `src/ScreenWatcher/Capture`: window finder + Windows.Graphics.Capture (WGC) window capture, client area cropped from the
  captured frame. PrintWindow is not used (it made the game flash white).
- `src/ScreenWatcher/Detection`: `IFrameDetector` (add new frame detectors here, e.g. ammo), death
  analyzer + detector, game-drop detector. Death = gauge dark + navy box, unless the box is certainly another ✓/✕ popup
  (`PopupReader`, detectors.json `popup`, for everyone since 1.6.2): kind Death / Other / Unreadable from both ends of the
  dialog's sentence. Only Other stops the alert; stretched HUD, covered text or buttons = gauge + box alone decide.
- `src/ScreenWatcher/Detection/Hud`: HUD value readers and their alert logic (`IHudDetector`): kill
  counter, item bar, buffs, war pillars, level line. Digit shapes for the kill counter are in `glyphs.json`,
  item icons in `icons.json` (both built from the labelled crops in `samples/labelled`); item counts are
  Tahoma digits rendered at start-up (`CountFont.cs`). Readings measured so far and what is still
  unverified: `samples/README.md`. `LevelDetector` reads the level line every poll for the EXP stall row and the
  EXP test only (no row, no alert). Removed in 1.6 for everyone: rows กระสุนปืนกลหมด, มิสไซล์หมด, น้ำมันต่ำกว่า,
  ช่องเก็บของเต็ม (+ "รีเซ็ต", Discord /reset), เลเวลอัพ, and the quest panel; old settings keys are dropped on load.
  Buffs (`BuffDetector.cs`, one class, own config each):
  "บัพมอน 300 ตัว" (EXP card, blue winged emblem, detectors.json `expCard`, id kept from 1.2) and
  "ใบฟ้า" (light blue card, `blueCard`, replaced the handshake buff in 1.4; old checkbox value migrated); emblem top rows searched along the whole top buff bar;
  "บัพมอน 300 ตัว ครบ 30 นาทีแล้ว" / "ใบฟ้าหมดแล้ว" after 10 s absent; lines 2 and 3 of the kill row, own checkboxes,
  "ตอนนี้" มีบัพ / ไม่มีบัพ; not in the unreadable rule. Alert picture = buff bar only (`buffBar`:
  from x 250, 22 rows, right end follows the yellow countdown text).
  Occlusion rule (all HUD rows): "empty/low" only on a positive read (digits read confidently, an
  item slot that positively looks empty); anything drawn over a part
  (tooltip, window, cursor) is unreadable and keeps the last value. Kill counter: the panel exists
  only while an EXP card is in use; done = last value >= 295 then no panel for 10 s; row shows
  "ครบแล้ว" / "ไม่มี"; only tooltip text over it makes it unreadable.
  War pillar (`WarPillar.cs`, detectors.json `warPillar`): icon boxes (blue line + light outline)
  searched along the strip under the gauge, plus panels stacked DOWNWARD under each one found
  (`stackPitchY` 55 at 1.0; the game stacks them, top one ends -> the rest shift up; order top->bottom); HH:MM read pixel-exactly as Tahoma (11 px at 1.0);
  pillars tracked by remaining time (never slot); one alert per pillar at <= N minutes (row
  "เสาวอ แจ้งเมื่อเหลือ N นาที", 1..120, default 10); no panel = "ไม่มี", "?" only under tooltip text.
  Pillar HP: red bar under the timer inside the icon box (fill columns +8..+42, rows +43..+47 from
  the blue corner at 1.0; length from the track's dark top border); fill red/orange/yellow, else empty;
  HP never rises, a drop counts after 2 consecutive polls; one alert per pillar per level 75/50/25
  ("เสาวอเลือดเหลือ X%!", same checkbox and crop); row "00:15 (80%) · 00:42 (100%)", "+N" when long.
  Flash (1.2.2): while attacked the whole icon box flashes red/pink <-> blue (blends too); a non-blue
  box counts by geometry (light outline, darker line) plus a pixel-exact timer or the HP track (border
  row darker than the row under the bar). Timer fallback when icon art touches the band: each glyph
  matched in its own box (ink + 4-neighbour halo, hollows ignored). Pillars and a pending HP drop
  survive polls without the panel; the row keeps its value for missingGraceSeconds (5).
- `src/ScreenWatcher/GunSwap`: owner-only "เปลี่ยนปืนอัตโนมัติ" (detectors.json `gunSwap`). Gate:
  `%LOCALAPPDATA%\ScreenWatcher\owner-features.flag` read once at start (`OwnerFeatures`); without it
  `Watcher.GunSwap` is null and there is no row. Never tell friends about it, never saved as on.
  `InventoryReader` finds the INVENTORY window anywhere (title text, else SPI + WP labels) and matches
  both 26x26 gun icons (equipped slot + grid; lock badge corner not compared; same gun 0.0, other gun
  18.4). `GunSwapper`: blue 21 s, yellow 50 s from the previous double-click (by hand: from the first
  frame with the new gun), then double-click the other gun at its place from the last poll
  (`ClickIfDue`, before capturing); verify within 2 s (never shifts the timer), retry 1 s after a failure.
  Extra polls (`ExtraPollDelay`, `Watcher.GunTick`: 4/s within 3 s of the due time and while verifying)
  run the gun swap only, never the other detectors; inventory closed -> "i" once; only while the game is
  `MustWait` is false (below); never switches itself off (1.6.1): 2 failed swaps in
  a row -> "มีปัญหา" message once, 30 s without input, try again (one "i" per try) for ever; one more message after
  10 min of failing, "กลับมาทำงานแล้ว" on the first success. Dead = waits, no failure. Game window gone -> stays on but
  sends nothing until item bar seen + ship alive for 10 s (`GameReady`). The game refuses a swap for ~20 s after the last one
  ("เวลาใช้ซ้ำ"), so no timer below ~21 s. Journal: `gun_swap`. Tests always fake `IGunInput`.
  Auto buffs (detectors.json `autoBuff`, `BuffModes`; lines directly under their buff lines, own Discord messages, sent
  even when the buff's own alert is off): both in `InventoryBuffMode.cs`. `BlueCardMode` "เติมใบฟ้าอัตโนมัติ": ใบฟ้า gone >= 10 s ->
  double-click any ใบฟ้า item in the INVENTORY grid (visible page first, else the bottom), back to the top; it is a WORN
  item ("Power Leveling Set"), the item bar key does nothing. `MonsterBuffMode` "กดบัพมอน 300 ตัวอัตโนมัติ": buff
  gone >= 10 s AND no kill panel >= 10 s (works without having seen a count; tooltip text over it = unknown) -> open the
  inventory, wheel to the bottom, double-click the card by picture, wheel to the top until the guns show. Both: only with
  the item bar seen and the ship alive for 10 s; buff must be back within 5 s; failure = message now and every 30 min,
  next try after 30 min. `OwnerActionQueue`: a mode holds it from its
  first input until the result is checked; the gun swap ignores frames meanwhile. Journal: `auto_buff`.
  Switching (`ActivatingInput` wraps the input, `IGameWindow` faked in tests): with another window in front,
  each input waits until the user holds no mouse button / Shift / Ctrl / Alt and has not typed or moved the
  mouse for 2 s (own SendInput not counted), then: SetForegroundWindow(game) (refused: one ALT tap, retry),
  act, game back to its z-order place, previous window back to the front. A minimised game is never restored.
  With the game already in front only the held-button rule applies. Never HWND_TOPMOST. Refused activation =
  nothing sent, journal `gun_swap` activate_refused, "สลับไปหน้าเกมไม่ได้" after the usual failure count.
  `OwnerModes`: runs the modes on each normal poll, popup first. Popup closer (detectors.json `popup`,
  `PopupCloser`): any centred navy band with ✓/✕ glyphs, only while a mode has an action waiting, in view >= 2 s -> ONE
  click on ✕, modes wait until it is gone (after 5 s they go on). Never when the HP gauge is not positively filled, never on
  the death dialog or an unreadable text (only kind Other), never on a stretched HUD. Journal: `gun_swap` popup_*.
- `src/ScreenWatcher/Collection`: optional "Collect data" mode (HUD crops + full frames saved to
  %LOCALAPPDATA%\ScreenWatcher\collect, size-capped; writes on a background thread).
- `src/ScreenWatcher/Diagnostics`: field-trial diagnostics, all under %LOCALAPPDATA%\ScreenWatcher:
  event journal (`journal\yyyy-MM-dd.jsonl`, 20 MB cap), alert evidence and /miss bundles
  (`evidence\`, 200 MB cap), hourly row statistics, in-memory HUD ring (~10 s). Collection modes
  ปิด / อัตโนมัติ / เปิดตลอด; the auto rules are `Collection/AutoCollectRules.cs`, numbers in
  detectors.json `diagnostics`.
- `src/ScreenWatcher/Alerts`: event -> Thai text + PNG (death: full client frame; HUD rows: crop of
  that HUD part), queued and sent with retries.
- `src/ScreenWatcher/Bot`: Discord bot (Guilds intent only, slash commands /ss, /miss, /exp). Token DPAPI-encrypted
  (`Config/TokenStore.cs`); never log or commit it (`Logging/AppLog` scrubs it).
- `src/ScreenWatcher/ExpTest`: "ทดสอบ EXP" (button + Discord /exp): exp gained over N minutes from the
  level line's percentage (`LevelReader.ReadPercent`, read only while a test runs), kills from the
  kill counter, map label crop (`Detection/Hud/MapLabel.cs`, compared on text pixels). Results in
  %LOCALAPPDATA%\ScreenWatcher\exp-tests.
- `src/ScreenWatcher/UI`: main window + settings page, built from `design/mockup-*.html`.
- `src/ScreenWatcher/Update`: notify-and-click updater (one-file exe only). Checks GitHub
  `releases/latest` on start and every 6 h (no token, silent on errors); on the banner click downloads
  `ScreenWatcher.exe` + `ScreenWatcher.exe.sig` to %TEMP%, verifies ECDSA P-256 with the public key
  in `UpdateSignature.PublicKey`, renames the running exe to `.old`, moves the new one in, restarts
  (`--after-update <pid>`), deletes `.old` on the next start.
- `tools/UpdateSigner`: release signer used by publish.ps1. Private key ONLY in
  `C:\ScreenWatcher-keys\update-signing-private.pem` (outside the repo; never commit, log or print it).
- `samples/`: reference images and their classification (`samples/README.md`).

## Commands
- Tests: `dotnet test tests/ScreenWatcher.Tests`
- Run: `dotnet run --project src/ScreenWatcher -c Release`
- Check the readers live without Discord: add `-- --no-send` (never connects or sends; alerts and
  row readings go to `%LOCALAPPDATA%\ScreenWatcher\log.txt`).
- One-file build for friends: `powershell -ExecutionPolicy Bypass -File .\publish.ps1` ->
  `dist\ScreenWatcher.exe` + `dist\ScreenWatcher.exe.sig` (self-contained win-x64 single file, no
  trimming, not compressed; dist\ is git-ignored and wiped first; signing needs the key above). Version: `<Version>` in `ScreenWatcher.csproj` (title shows
  Major.Minor). detectors.json, glyphs.json, icons.json and the guide are embedded resources
  (`AppFiles.cs`; a file next to the exe wins). Try a fresh install without touching real data:
  set `SCREENWATCHER_DATA` to an empty folder (replaces %LOCALAPPDATA%\ScreenWatcher).

## GitHub upload rule
- After every finished, committed change whose touched tests pass: push to origin main
  automatically (`git push origin main`, code backup only), without asking.
- Before every push, list the files changed since origin/main and stop and report (do not push) if
  one is over 50 MB, matches the exclusions below, or contains a token, key or other secret.
- release = only if the owner typed "release": create GitHub release vX.Y.Z from the csproj version with the signed dist exe; requires a prior test by the owner.
  Before any release, launch the built `dist\ScreenWatcher.exe --no-send` for 20 s (with
  `SCREENWATCHER_DATA` pointing to a scratch copy, never the real data) and confirm the main window
  opens and `app_start` is logged in that folder's journal (1.3.0 shipped crashing in the window's
  constructor; unit tests alone did not catch it). Attach BOTH `ScreenWatcher.exe` and `ScreenWatcher.exe.sig` (exact names; the in-app updater ignores a release without both).
- Never push tokens, signing keys, samples/, dist/, bin/, obj/. Never force-push, delete branches, or delete releases.
