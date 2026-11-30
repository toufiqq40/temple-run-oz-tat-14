# Temple Run: Oz — Android 14 rebuild tooling

Patches that make **Temple Run: Oz 1.7.0** (`com.disney.TempleRunOz.goo`) install and
run correctly on modern Android — verified on Android 14 / SDK 34 — plus a working
"HUD framing" fix, a "Lands of Oz" on/off switch and a coin/gem wallet.

**This repository contains no game data.** It is a build script plus IL/smali patch
tools: you point it at your own copy of `Temple-Run-v1-7-0.apk` and it produces a
patched APK locally. Nothing is redistributed.

## Requirements

- Windows (the scripts are PowerShell), Linux/macOS works if you translate the
  manifest edits or run the two `dotnet` tools by hand
- **JDK/JRE 8+** (`java` on PATH) — for apktool and the signer
- **.NET SDK 8+** (`dotnet` on PATH) — for the two IL patch tools
- Your own `Temple-Run-v1-7-0.apk`

## Quick start

```powershell
git clone <this repo>; cd <this repo>

# 1. fetch apktool + uber-apk-signer into .\tools
powershell -ExecutionPolicy Bypass -File .\tools\download-tools.ps1

# 2. patch, rebuild, sign
powershell -ExecutionPolicy Bypass -File .\apply-patches.ps1 -OriginalApk C:\path\to\Temple-Run-v1-7-0.apk

# 3. install
adb install -r .\Temple-Run-Oz-Android14-fixed.apk
```

The output is signed with a generated **debug** key, so uninstall the Play Store copy
first. Later reinstalls of this build keep your saves.

If `dotnet restore` complains `NU1100 / no sources found`, the bundled `NuGet.config`
already pins nuget.org for you — that file exists precisely because some machines ship
with zero package sources configured.

## The 13 patches

| # | Where | Patch |
|---|---|---|
| 1 | `apktool.yml` | `targetSdkVersion` 22 → 28 (Android 14 refuses to install `targetSdk < 23`) |
| 2 | manifest | `<uses-library org.apache.http.legacy>` |
| 3 | manifest | `android:usesCleartextTraffic="true"` |
| 4 | manifest | `unityplayer.SkipPermissionsDialog="true"` |
| 5 | manifest | Google Maps library made optional |
| 6 | `UnityEngine.dll` | `Application.persistentDataPath` returns a real path |
| 7 | `IabHelper.smali` | explicit `InAppBillingService.BIND` intent |
| 8 | `Assembly-CSharp.dll` | NGUI `UIRoot` scales by width, not height |
| 9 | `TempleRunOzActivity.smali` | opt in to the display cutout |
| 10 | `Assembly-CSharp.dll` | top safe-area inset for top-anchored UI |
| 11 | `Assembly-CSharp.dll` | "Lands of Oz" cannot be entered + in-game toggle |
| 12 | `Assembly-CSharp.dll` | power-up/achievement banner and pickup name actually hide |
| 13 | `Assembly-CSharp.dll` | wallet: 999,999 coins + 1,000 gems |

### 2. Apache HTTP legacy library
For `targetSdk >= 28` Android removes Apache HTTP from the boot classpath. The bundled
HockeyApp crash reporter builds its HTTP client with it, so a background thread throws
`NoClassDefFoundError: org.apache.http.params.BasicHttpParams` and Unity's
uncaught-exception handler kills the process ~2 s after launch. Declaring the shared
library fixes it for the whole app (Google Play Services, MoPub/Volley, Tapjoy,
ThreatMetrix and the Unity downloader all use it too). `required="false"` keeps the APK
installable where the jar is absent.

### 3. Cleartext traffic
`targetSdk 28` blocks plain `http://` by default; the game talks to
`http://amps.tapulous.com` and various ad/analytics endpoints.

### 4. Skip the Unity permissions dialog
Unity 5.3's runtime-permission helper crashes on Android 12+ with
`Unable to query for permission: Fragment null must be a public static class`. The game
needs no runtime permission once patch 6 is in place.

### 6. `Application.persistentDataPath`
This is the original black screen. Unity 5.3's native code computes the path only when
`checkCallingOrSelfPermission("android.permission.WRITE_EXTERNAL_STORAGE")` is granted
**and** external storage is mounted. Android 13/14 can never grant that permission, so
the getter returns `""` and every file operation becomes
`Access to the path "/..." is denied` → `UIManagerOz.StartDownloadPrompts()` aborts →
black screen. The P/Invoke stub is replaced with IL that ensures and returns the app's
private files dir:

```csharp
Directory.CreateDirectory("/data/data/com.disney.TempleRunOz.goo/files");
return "/data/data/com.disney.TempleRunOz.goo/files";
```

Note: patching the IL also requires clearing the **`PInvokeImpl` method-attribute bit**;
otherwise Cecil writes the assembly but silently drops the new method body.

### 7. Explicit billing intent
`InAppBillingService.BIND` is implicit; Android 12+ throws
`IllegalArgumentException: Service Intent must be explicit`. Adds
`intent.setPackage("com.android.vending")`.

### 8. HUD / UI was cut off left and right
The UI is NGUI, authored on an **iPhone 5 canvas (640×1136, 16:9)**.
`UIRoot.Update()` scaled by screen *height*, so the visible UI width was
`manualHeight × (width/height)` = 534 units against a 640-unit canvas on a 1080×2296
screen: the outer 53 units (~106 px) were clipped on each side, which is why the shield
badge and coin counters were half off-screen and the title logo lost its T and N.
(The game even shipped `UIManagerOz.ResizeUIRoots()` to fix exactly this, but only when
`Screen.height == 1136` — i.e. on the iPhone 5.)

Now scales by **width** with a ~3 % margin so widgets flush with the design edge keep
their border:

```csharp
manualHeight = 660 * Screen.height / Mathf.Max(1, Screen.width);
```

On a 16:9 device this evaluates to ~1137, i.e. the original behaviour, so the fix is
resolution-agnostic.

### 9. Black bar under the camera notch
The app was already immersive (`vsysui=...FULLSCREEN...IMMERSIVE_STICKY`) but never said
how to handle the display cutout, so the system inset the window by the notch height
(`frame=[0,104][1080,2400]`). `onCreate()` now opts in, guarded for API 28+:

```java
WindowManager.LayoutParams lp = getWindow().getAttributes();
lp.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
getWindow().setAttributes(lp);
```

Window becomes `[0,0][1080,2400]`. Note the panel's rounded corners (radius ~108 px)
still clip anything the game pins exactly to a corner — that is physical, not fixable
from the APK.

### 10. Top safe-area inset
Patch 9 moved the HUD up 104 px into the notch band, clipping the shield badge and the
score/coin counters. NGUI places edge-anchored widgets in `UIAnchor.Update()`:

```csharp
if (side == Side.Top || side == Side.TopLeft || side == Side.TopRight)
    pos.y = rect.yMax;            // now: rect.yMax - 100f
```

Bottom-anchored UI is untouched, so the bottom action bar stays flush.

### 11. "Lands of Oz" can never be entered + in-game toggle
`World of Oz → Lands` has a `Lands of Oz` row ("Visit Winkie Country, Dark Forest and
Emerald City"). The lands are Unity **environment sets**, and one counter gates both the
"turn here to change land" junction pieces and the destination choice:

```csharp
// TrackBuilder.ChooseNextTrackPiece
if (EnvironmentSetManager.SharedInstance.LocallyAvailableCount() <= 1) { /* no junction */ }
// TransitionSignDecider.chooseDestination
if (EnvironmentSetManager.SharedInstance.LocallyAvailableCount() <= 1) return;
```

| Method | Change |
|---|---|
| `EnvironmentSetManager.LocallyAvailableCount()` | `1` unless the flag is on |
| `UIWorldOfOzList.RefreshData()` | row reads `ACTIVE` when on, `INSTALL` when off |
| `UIWorldOfOzList.CellButtonPressed()` | the row's button toggles the flag instead of starting the dead DLC download |
| `WorldOfOzCellData.Refresh()` | keeps the *clickable* button in both states (the "installed" badge was a dead status sprite wired to a handler that does not exist in this build) |

Default is **disabled** (flag absent → 0), so a fresh install never leaves the base land.
The row's button is the in-game switch: `INSTALL` = disabled, `ACTIVE` = enabled.

Getting that switch to work took three separate bugs:
`RefreshData()` bails out early when `deviceSupportsHiRes` is false, so the row state was
never recomputed; the toggle was first patched into the *wrong* `StartDownloadPrompts`
call site (`cell0`/HD Assets instead of `cell1`/Lands); and the enabled state was a grey
`ACTIVE` *badge* wired to `OnWorldOfOzCellPressed`, a method that does not exist here —
`SendMessage` uses `DontRequireReceiver`, so it failed silently forever.

### 12. Power-up / achievement banner never disappeared
Two independent widgets:

**The banner** (`PopupNotification`) slides between local `y=0` (shown) and
`UpPosition` (hidden), and the *only* thing that deactivates it is iTween's `oncomplete`
→ `HideComplete()`. That callback never fires here, so the banner parked half-way up
forever and the static `showingPopup` stayed `true`. Fixed by: hidden offset 140 → 300
units, post-slide wait 0.15 → 0.32 s (the tween is 0.25 s), an explicit
`HideComplete()` after the slide, `SetActiveRecursively` → `SetActive` (obsolete Unity
3.x API in the hide path), and a watchdog in `Update()` plus `OnDisable()`.

**The pickup name** (`BonusButtons.DescriptionLabel`, from the `Pkp_*` keys) is a
different object. `ShowText(false)` lerps it to `y = 300`, but its shown position is
`y = 100`, so it only travelled ~200 units and parked just above the HUD — still
readable, and every new pickup re-wrote it. Hidden target 300 → **1200**.

### 13. Wallet
The save (`stats.sav`) is JSON produced by `MiniJSON.Json.Serialize` after going through
`SaveLoad.Save`, which wraps the payload — hand-editing risks tripping its integrity
handling. So the balance is set inside the game: both **instance** constructors of
`PlayerStats` end with

```csharp
coinCount = 999999;            // coins
specialCurrencyCount = 1000;   // gems — the game's internal name for gems
```

One ctor runs for a fresh profile, the other when the save is loaded, so the wallet is
re-applied on every profile load. `stats.sav` itself is never modified.

(`MethodDefinition.IsConstructor` is true for `.cctor` too; that one has no `this`, so
it has to be excluded or the static initializer gets invalid IL. This repository hit
that bug and the audit below is how it was caught.)

## How this was verified

- **Instruction-level diff** of every method in `Assembly-CSharp.dll` and
  `UnityEngine.dll` against binaries extracted from the untouched original APK
  (LCS diff over `opcode + operand`). Result: 14 methods changed + 1 added in
  `Assembly-CSharp`, 1 changed in `UnityEngine`, nothing else.
- **Invariants with no false positives** over every method: `ldarg` index in range
  (catches `ldarg.0` in static methods), all branch targets still present, no
  fall-through off the end.
- **Reproducibility**: running `apply-patches.ps1` against the original APK reproduces
  the reference build — 1721 of 1723 APK entries byte-identical, and the other two
  (`AndroidManifest.xml`, `classes.dex`) are semantically identical (whitespace/comment
  differences only; smali instructions compare equal).
- **Runtime**: installed and played on a Xiaomi 24117RN76G, Android 14 / SDK 34 —
  install without `--bypass-low-target-sdk-block`, gameplay, saves, pause/resume,
  fullscreen, the lands toggle, banner/pickup-name hide, and the wallet.

## Compatibility

| Android | Status |
|---|---|
| 14 (SDK 34) | **Verified**, as above |
| 9–13 | Expected fine — every patch applies or is a no-op |
| 5–8.1 | Expected fine — the cutout code is `SDK_INT >= 28`-guarded; Apache HTTP comes from the bootclasspath |
| 4.x | Should install/run, untested; the UI patches change the layout |
| 64-bit-only devices | **Will not run** — the game ships `armeabi-v7a` + `x86` only, there is no `arm64-v8a` and none can be added |

Three things would break it: 64-bit-only hardware; a future Android release raising the
low-target block above 28; and a package rename (patch 6 hardcodes the package path).

## Tuning

The mod options are constants near the top of `tools/patch-assembly-csharp/Program.cs`:

```csharp
const int   DesignWidth = 660;    // UI fit-width reference (+3 % margin)
const float TopInset    = 100f;   // top safe-area inset in px (104 px notch band here)
const int   GrantCoins  = 999999;
const int   GrantGems   = 1000;
```

The 100 px inset is tuned to this panel; on a notchless phone the top HUD would simply
sit 100 px lower than vanilla.

## Licence

The scripts and patch tools here are MIT — see `LICENSE`. They contain no game code or
artwork. Temple Run: Oz is © Disney; you are responsible for using this only with a copy
you are entitled to, and patching a commercial APK may be restricted by its licence/EULA.
