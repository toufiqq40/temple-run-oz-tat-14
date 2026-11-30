# Temple Run: Oz — make it run on Android 14

**Temple Run: Oz 1.7.0** (2013, Unity 5.3.5f1) won't install on Android 14, and even if
you force it in it launches to a black screen. This repository is a build script that
fixes all of that, plus a handful of UI bugs, on a copy of the game **you already own**.

| Fixed build, main menu | In a run |
|---|---|
| ![Main menu](docs/screenshots/01-menu.jpg) | ![Gameplay](docs/screenshots/02-gameplay.jpg) |

**This repo contains no game files.** It ships a script and two small patch tools; you
supply the APK, everything happens on your machine. That's deliberate — it keeps the
project legal to host and lets you see exactly what gets changed.

---

## What you need

| # | Thing | Notes |
|---|---|---|
| 1 | **A PC with Windows** | the scripts are PowerShell. Linux/macOS: see [Not on Windows](#not-on-windows) |
| 2 | **Java 8 or newer** | run `java -version` to check — [adoptium.net](https://adoptium.net/) if missing |
| 3 | **.NET SDK 8 or newer** | run `dotnet --version` to check — [dotnet.microsoft.com](https://dotnet.microsoft.com/download) |
| 4 | **Android platform-tools** (for `adb`) | [download](https://developer.android.com/tools/releases/platform-tools) — needed to install the result |
| 5 | **Your own copy of the APK**, version **1.7.0** | see below |
| 6 | ~500 MB free disk | decompiled files + intermediate APKs |

### Getting the APK

The cleanest way is to pull it off a device that already has the game installed:

```powershell
adb shell pm path com.disney.TempleRunOz.goo
# package:/data/app/~~AbCd==/com.disney.TempleRunOz.goo-EfGh==/base.apk

adb pull "/data/app/~~AbCd==/com.disney.TempleRunOz.goo-EfGh==/base.apk" .\Temple-Run-v1-7-0.apk
```

Copy the path your `pm path` printed — it differs per device and per install.

The file must be **versionName 1.7.0 / versionCode 78**. If it's a different version the
script stops with `anchors did not match` instead of producing a broken APK.

---

## Step by step

### 1. Get this repository

```powershell
git clone https://github.com/toufiqq40/temple-run-oz-tat-14
cd temple-run-oz-tat-14
```

No git? Click **Code → Download ZIP**, then extract it and open a terminal in that folder.

### 2. Fetch the build tools (once)

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\download-tools.ps1
```

That downloads `apktool` (unpacks/repacks the APK) and `uber-apk-signer` (signs it) into
`tools\`. They're third-party open-source tools; the script fetches them from their
official GitHub releases.

> `-ExecutionPolicy Bypass` matters — without it Windows may refuse to run any `.ps1`
> with *"running scripts is disabled on this system"*.

### 3. Build

```powershell
powershell -ExecutionPolicy Bypass -File .\apply-patches.ps1 -OriginalApk "C:\path\to\Temple-Run-v1-7-0.apk"
```

Takes 2–4 minutes. You'll see each patch reported as it lands:

```
=== Patch 1/12: targetSdkVersion 22 -> 28 ===
=== Patches 2-5/12: AndroidManifest.xml ===
  ok: org.apache.http.legacy
  ok: usesCleartextTraffic
  ok: unityplayer.SkipPermissionsDialog
  ...
=== Rebuilding ===
=== Signing (v1+v2+v3, zipaligned) ===
=== Done ===
  C:\...\Temple-Run-Oz-Android14-fixed.apk  (79,919,978 bytes)
```

### 4. Install it

The result is signed with a generated debug key, so it can't overwrite the Play Store
copy — uninstall that first:

```powershell
adb uninstall com.disney.TempleRunOz.goo
adb install .\Temple-Run-Oz-Android14-fixed.apk
```

Prefer to copy the APK to the phone and tap it? That works too — but you must uninstall
the old copy first, or you'll get `App not installed`.

⚠️ Uninstalling deletes your saves. Later updates of *this* build can go on top with
`adb install -r`, which keeps them.

### 5. Play

First launch takes ~10 s (Unity is unpacking). You should land on the menu with the
game filling the screen, notch and all.

---

## What you get

Twelve fixes. The first six are what make it work at all; the rest are the UI bugs you'd
otherwise hit within a minute of playing.

| What was broken | Now |
|---|---|
| Android 14 refuses to install it (`targetSdkVersion 22`) | installs normally, no bypass flags |
| Black screen at launch, `Access to the path "/" is denied` | saves to a real path |
| Crash ~2 s after launch (`org.apache.http` missing) | crash reporter works again |
| HUD cut off left and right, title logo missing letters | UI scaled to the screen width |
| Black bar under the camera notch | true fullscreen |
| HUD sitting inside the notch / corner curve | 100 px safe-area inset |
| "Lands of Oz" teleports you to half-loaded areas | disabled, with an in-game switch |
| Power-up / achievement banner and pickup text never disappeared | they slide away properly |
| Billing service intent crash on Android 12+ | explicit intent |
| Unity permission dialog crash on Android 12+ | skipped (not needed) |

The Lands switch lives at **World of Oz → Lands**: the row reads `INSTALL` when disabled
and `ACTIVE` when enabled. Disabled by default, so a fresh install stays on the base
Yellow Brick Road.

Zoom on the fixed HUD — the badge clears the camera punch-hole and the panel's
rounded corner, and the counter bar stays inside the frame:

![HUD detail](docs/screenshots/03-hud-notch.jpg)

Coin and gem progress is **not** touched — a patched build earns and spends like a
normal save.

---

## Something went wrong?

| Message | What to do |
|---|---|
| `running scripts is disabled on this system` | you dropped `-ExecutionPolicy Bypass` |
| `Missing tools\apktool.jar or tools\uber-apk-signer.jar` | run step 2 first |
| `ERROR: apktool decode failed` | the APK is corrupt or not an APK — check it's 1.7.0 |
| `manifest unchanged - anchors did not match` | wrong game version, or the APK was already patched. Use a clean original |
| `NU1100: Unable to resolve 'Mono.Cecil'` / `no sources found` | the bundled `NuGet.config` should cover it; if not, check internet or VPN |
| `INSTALL_FAILED_UPDATE_INCOMPATIBLE` | old Play Store copy still installed → `adb uninstall` first |
| `INSTALL_FAILED_NO_MATCHING_ABIS` | your phone is 64-bit-only — see below |
| Builds fine but crashes on launch | you patched an already-patched APK. Re-extract the original and retry |

Logs help: `adb logcat | findstr Unity` while launching.

---

## Which phones and Android versions?

| | |
|---|---|
| **Tested on** | Xiaomi 24117RN76G, Android 14 (SDK 34) — install, full runs, saves, pause/resume |
| **Expected to work** | Android 9–15 on any **32-bit-capable ARM** device; Android 5–8 should also work |
| **Will not run** | **64-bit-only phones** — Pixel 7/8/9, Galaxy S23/S24/S25 and most 2023+ flagships. The game ships `armeabi-v7a` + `x86` libraries only, there is no `arm64-v8a` build and none can be added |

Future risk in one line: the APK targets SDK 28. Android 14+ requires ≥ 23, so it's fine
today; if a future Android raises that floor above 28, the manifest target has to move up
too.

---

## Before / after

| Before — black notch bar, HUD running off both edges | After — HUD fully inside the screen |
|---|---|
| ![Before](docs/screenshots/04-before-clipping.jpg) | ![After](docs/screenshots/02-gameplay.jpg) |

---

## The technical details

### 1. `targetSdkVersion` 22 → 28
Android 14 refuses to install anything below 23. 28 is the last value before scoped
storage and the Apache-HTTP removal add further behaviour changes.

### 2. `<uses-library android:name="org.apache.http.legacy"/>`
For `targetSdk >= 28` Android removes Apache HTTP from the boot classpath. The bundled
HockeyApp crash reporter builds its HTTP client with it, so a background thread throws
`NoClassDefFoundError: org.apache.http.params.BasicHttpParams` and Unity's
uncaught-exception handler kills the process ~2 s after launch. `required="false"` keeps
the APK installable where the jar is absent.

### 3. `android:usesCleartextTraffic="true"`
`targetSdk 28` blocks plain `http://`; the game talks to `http://amps.tapulous.com` and
several ad/analytics endpoints.

### 4. `unityplayer.SkipPermissionsDialog="true"`
Unity 5.3's runtime-permission helper crashes on Android 12+ with
`Unable to query for permission: Fragment null must be a public static class`. Once patch
6 is in, the game needs no runtime permission at all.

### 5. Google Maps library made optional
Leftover from an ad SDK; `required="false"` lets the APK install on ROMs that don't ship it.

### 6. `UnityEngine.Application.persistentDataPath`
The original black screen. Unity 5.3 computes the path only when
`checkCallingOrSelfPermission("android.permission.WRITE_EXTERNAL_STORAGE")` is granted
**and** external storage is mounted. Android 13/14 can never grant that permission, so
the getter returns `""`, every file operation becomes `Access to the path "/..." is
denied`, `UIManagerOz.StartDownloadPrompts()` aborts and the game sits on a black screen.
The P/Invoke stub is replaced with IL that ensures and returns the app's private files
directory.

Patching this also requires clearing the **`PInvokeImpl` method-attribute bit** —
otherwise Mono.Cecil writes the assembly but silently drops the new method body.

### 7. Explicit `InAppBillingService.BIND` intent
Implicit service intents throw `IllegalArgumentException: Service Intent must be
explicit` on Android 12+. Adds `intent.setPackage("com.android.vending")`.

### 8. UI scaled by width instead of height
The UI is NGUI, authored on an iPhone 5 canvas (640×1136, 16:9). `UIRoot.Update()` scaled
by *height*, so the visible UI width was `manualHeight × (width/height)` = 534 units
against a 640-unit canvas: the outer ~53 units were clipped on each side. That's why the
shield badge and coin counters were half off-screen and the title logo lost its T and N.

Now `manualHeight = 660 * screenHeight / screenWidth` — width-driven, with a ~3 % margin so
edge-flush widgets keep their border. On a 16:9 screen this evaluates to the original
value, so it is resolution-agnostic.

### 9. Display cutout opt-in
The app was already immersive but never declared cutout handling, so the system inset the
window by the notch height (`frame=[0,104][1080,2400]`). `onCreate()` now sets
`layoutInDisplayCutoutMode = SHORT_EDGES`, guarded for API 28+.

### 10. Top safe-area inset
Patch 9 moved the HUD up into the notch band. NGUI anchors edge widgets in
`UIAnchor.Update()`, so `pos.y = rect.yMax` became `rect.yMax - 100f` for top-anchored
widgets only — bottom bars stay flush.

### 11. "Lands of Oz"
The lands are Unity environment sets, and a single counter gates both the "turn here to
change land" junctions and the destination choice:

```csharp
// TrackBuilder.ChooseNextTrackPiece / TransitionSignDecider.chooseDestination
if (EnvironmentSetManager.SharedInstance.LocallyAvailableCount() <= 1) { /* stay put */ }
```

`LocallyAvailableCount()` now returns `1` unless a saved flag is on, the World-of-Oz row
mirrors that flag, and the row's button toggles it. Three separate bugs had to be fixed
for the switch to work at all: `RefreshData()` bails out early when
`deviceSupportsHiRes` is false; the toggle was first patched into the wrong
`StartDownloadPrompts` call site; and the enabled state was a grey `ACTIVE` *badge* wired
to `OnWorldOfOzCellPressed`, a method that doesn't exist in this build
(`SendMessage` uses `DontRequireReceiver`, so it failed silently forever).

### 12. Banner / pickup-name cleanup
Two independent widgets. The banner (`PopupNotification`) hides only when iTween's
`oncomplete` fires `HideComplete()` — which never happens here, so it parked half-way up
forever. Fixed with a larger hidden offset (140 → 300), a longer post-slide wait
(0.15 → 0.32 s), an explicit `HideComplete()` call, `SetActiveRecursively` → `SetActive`,
and a watchdog in `Update()`/`OnDisable()`. The pickup name
(`BonusButtons.DescriptionLabel`) lerped to `y = 300` but its shown position is `y = 100`,
so it only moved ~200 units and stayed readable; hidden target is now `1200`.

### How this was verified

- **Instruction-level diff** of every method in `Assembly-CSharp.dll` and
  `UnityEngine.dll` against binaries extracted from an untouched original APK: 12 methods
  changed + 1 added in `Assembly-CSharp`, 1 changed in `UnityEngine`, nothing else.
- **Invariants with no false positives** over every method: `ldarg` index in range (this
  is what catches `ldarg.0` in static methods), branch targets present, no fall-through.
- **Reproducibility**: running `apply-patches.ps1` reproduces the reference build — 1721
  of 1723 APK entries byte-identical, the other two (`AndroidManifest.xml`,
  `classes.dex`) semantically identical.
- **Runtime**: installed and played on the Android 14 device above.

---

## Not on Windows?

The two patch tools are plain .NET console apps and run anywhere:

```bash
dotnet run --project tools/patch-unityengine -c Release -- path/to/assets/bin/Data/Managed
dotnet run --project tools/patch-assembly-csharp -c Release -- path/to/assets/bin/Data/Managed
```

`apply-patches.ps1` is the Windows glue. If PowerShell isn't available, its steps are
easy to follow by hand: `apktool d`, apply the three manifest edits and two smali edits
described above, run the two tools, `apktool b`, then sign. Pull requests porting it to a
bash script are welcome.

## Tuning

Mod options are constants at the top of `tools/patch-assembly-csharp/Program.cs`:

```csharp
const int   DesignWidth = 660;    // UI fit-width reference (+3 % margin)
const float TopInset    = 100f;   // top safe-area inset in px (104 px notch band here)
```

The 100 px inset is tuned to a 104 px punch-hole. On a notchless phone the top HUD simply
sits 100 px lower than vanilla — cosmetic, not a bug.

## Licence

The scripts and patch tools are MIT — see [LICENSE](LICENSE). They contain no game code or
artwork. *Temple Run: Oz* is © Disney; use this only with a copy you are entitled to, and
note that patching a commercial APK may be restricted by its licence/EULA.
