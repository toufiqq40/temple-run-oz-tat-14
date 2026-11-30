<#
.SYNOPSIS
    Rebuilds Temple Run: Oz 1.7.0 so it installs and runs correctly on modern
    Android (tested on Android 14 / SDK 34), from an APK you already own.

.DESCRIPTION
    Nothing copyrighted is included in this repository. This script takes your own
    copy of Temple-Run-v1-7-0.apk, decompiles it, applies 13 source-level patches,
    rebuilds and signs it. See README.md for what each patch does and why.

.PARAMETER OriginalApk
    Path to your clean Temple-Run-v1-7-0.apk.

.PARAMETER OutApk
    Where to write the patched, signed APK.

.PARAMETER WorkDir
    Scratch directory (decompiled tree + intermediate APKs).

.EXAMPLE
    pwsh ./apply-patches.ps1 -OriginalApk ~/Downloads/Temple-Run-v1-7-0.apk
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OriginalApk,
    [string]$OutApk = "Temple-Run-Oz-Android14-fixed.apk",
    [string]$WorkDir = (Join-Path $PSScriptRoot "work")
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

function Step($msg) { Write-Host ""; Write-Host "=== $msg ===" -ForegroundColor Cyan }
function Fail($msg) { Write-Host "ERROR: $msg" -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- prerequisites
Step "Checking prerequisites"

$OriginalApk = (Resolve-Path $OriginalApk).Path
if (-not (Test-Path $OriginalApk)) { Fail "APK not found: $OriginalApk" }

$java = Get-Command java -ErrorAction SilentlyContinue
if (-not $java) { Fail "java not found on PATH (need JDK/JRE 8+)." }

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) { Fail "dotnet not found on PATH (need .NET SDK 8+)." }

$apktool  = Join-Path $PSScriptRoot "tools\apktool.jar"
$signer   = Join-Path $PSScriptRoot "tools\uber-apk-signer.jar"
if (-not (Test-Path $apktool) -or -not (Test-Path $signer)) {
    Fail "Missing tools\apktool.jar or tools\uber-apk-signer.jar. Run tools\download-tools.ps1 first."
}

$dec = Join-Path $WorkDir "decompiled"
Remove-Item $WorkDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null

# ------------------------------------------------------------------- decompile
Step "Decompiling"
& java -jar $apktool d -f -o $dec $OriginalApk
if ($LASTEXITCODE -ne 0) { Fail "apktool decode failed." }

# ------------------------------------------------------- 1. targetSdkVersion
Step "Patch 1/13: targetSdkVersion 22 -> 28"
$yml = Join-Path $dec "apktool.yml"
$txt = Get-Content $yml -Raw
if ($txt -notmatch "targetSdkVersion:\s*28") {
    $txt = [regex]::Replace($txt, "targetSdkVersion:\s*\d+", "targetSdkVersion: 28")
    Set-Content $yml $txt -NoNewline
}
Write-Host "  targetSdkVersion: 28"

# -------------------------------------------------------------- 2..5 manifest
Step "Patches 2-5/13: AndroidManifest.xml"
$mf = Join-Path $dec "AndroidManifest.xml"
$m = Get-Content $mf -Raw
$orig = $m

# 2. Apache HTTP legacy library: removed from the boot classpath for targetSdk >= 28.
#    The bundled HockeyApp crash reporter builds its HTTP stack with it; without this
#    the background crash-report thread throws and Unity kills the process.
if ($m -notmatch 'org\.apache\.http\.legacy') {
    $m = $m.Replace(
        '<uses-library android:name="com.google.android.maps"/>',
        '<uses-library android:name="com.google.android.maps" android:required="false"/><uses-library android:name="org.apache.http.legacy" android:required="false"/>')
}

# 3. The game talks to plain http:// ad and analytics endpoints.
if ($m -notmatch 'usesCleartextTraffic') {
    $m = [regex]::Replace($m, '(<application\b[^>]*?)(\s*>)', '$1 android:usesCleartextTraffic="true"$2')
}

# 4. Unity 5.3's runtime-permission helper crashes on Android 12+ ("Fragment null must
#    be a public static class"); the game needs no runtime permission once patch 6 fixes
#    persistentDataPath, so skip the dialog entirely.
if ($m -notmatch 'unityplayer\.SkipPermissionsDialog') {
    $m = $m.Replace('</application>',
        '<meta-data android:name="unityplayer.SkipPermissionsDialog" android:value="true"/></application>')
}

# 5. Google Maps shared library is a leftover from an ad SDK; make it optional so the
#    APK installs on ROMs that don't ship it.
if ($m -match '<uses-library android:name="com.google.android.maps"/>') {
    $m = $m.Replace('<uses-library android:name="com.google.android.maps"/>',
                    '<uses-library android:name="com.google.android.maps" android:required="false"/>')
}

if ($m -eq $orig) { Fail "manifest unchanged - anchors did not match, refusing to produce a broken APK." }
Set-Content $mf $m -NoNewline
foreach ($needle in @('org.apache.http.legacy', 'usesCleartextTraffic', 'unityplayer.SkipPermissionsDialog', 'com.google.android.maps" android:required="false"')) {
    if ($m -notmatch [regex]::Escape($needle)) { Fail "manifest verification failed: $needle missing" }
    Write-Host "  ok: $needle"
}

# ------------------------------------------------- 7. explicit billing intent
Step "Patch 7/13: explicit InAppBillingService.BIND intent"
$iab = Join-Path $dec "smali\com\prime31\util\IabHelper.smali"
$lines = Get-Content $iab
if (($lines -join "`n") -notmatch 'setPackage\(Ljava/lang/String;\)Landroid/content/Intent;') {
    $bind = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match 'const-string v2, "com\.android\.vending\.billing\.InAppBillingService\.BIND"') { $bind = $i; break }
    }
    if ($bind -lt 0) { Fail "IabHelper: BIND service string not found." }
    $init = -1
    for ($i = $bind; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match 'invoke-direct \{v1, v2\}, Landroid/content/Intent;-><init>\(Ljava/lang/String;\)V') { $init = $i; break }
    }
    if ($init -lt 0) { Fail "IabHelper: Intent constructor not found after BIND string." }
    $insert = @(
        '',
        '    const-string v2, "com.android.vending"',
        '',
        '    invoke-virtual {v1, v2}, Landroid/content/Intent;->setPackage(Ljava/lang/String;)Landroid/content/Intent;'
    )
    $new = @($lines[0..$init]) + $insert + @($lines[($init + 1)..($lines.Count - 1)])
    Set-Content $iab $new
}
Write-Host "  ok: setPackage(com.android.vending)"

# ------------------------------- 9. draw under the display cutout (notch)
Step "Patch 9/13: draw under the display cutout"
$act = Join-Path $dec "smali\com\disney\troz\TempleRunOzActivity.smali"
$lines = Get-Content $act
if (($lines -join "`n") -notmatch 'layoutInDisplayCutoutMode') {
    $start = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\.method protected onCreate\(') { $start = $i; break }
    }
    if ($start -lt 0) { Fail "TempleRunOzActivity: onCreate not found." }
    $end = -1
    for ($i = $start; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^\.end method') { $end = $i; break } }
    if ($end -lt 0) { Fail "TempleRunOzActivity: end of onCreate not found." }
    $ret = -1
    for ($i = $start; $i -lt $end; $i++) { if ($lines[$i] -match '^\s*return-void\s*$') { $ret = $i } }
    if ($ret -lt 0) { Fail "TempleRunOzActivity: no return-void in onCreate." }
    $insert = @(
        '    # Android 14 fix: opt in to the display cutout, otherwise the system',
        '    # insets the window by the notch height and the game shows a black bar.',
        '    sget v0, Landroid/os/Build$VERSION;->SDK_INT:I',
        '',
        '    const/16 v1, 0x1c',
        '',
        '    if-lt v0, v1, :cond_cutout_done',
        '',
        '    invoke-virtual {p0}, Lcom/disney/troz/TempleRunOzActivity;->getWindow()Landroid/view/Window;',
        '',
        '    move-result-object v0',
        '',
        '    invoke-virtual {v0}, Landroid/view/Window;->getAttributes()Landroid/view/WindowManager$LayoutParams;',
        '',
        '    move-result-object v1',
        '',
        '    const/4 v2, 0x1',
        '',
        '    iput v2, v1, Landroid/view/WindowManager$LayoutParams;->layoutInDisplayCutoutMode:I',
        '',
        '    invoke-virtual {v0, v1}, Landroid/view/Window;->setAttributes(Landroid/view/WindowManager$LayoutParams;)V',
        '',
        '    :cond_cutout_done'
    )
    $new = @($lines[0..($ret - 1)]) + $insert + @($lines[$ret..($lines.Count - 1)])
    Set-Content $act $new
}
Write-Host "  ok: layoutInDisplayCutoutMode = SHORT_EDGES"

# ------------------------------------------ 6, 8, 10-13: managed assemblies
$managed = Join-Path $dec "assets\bin\Data\Managed"

Step "Patch 6/13: UnityEngine.Application.persistentDataPath"
& dotnet run --project (Join-Path $PSScriptRoot "tools\patch-unityengine") -c Release -- $managed
if ($LASTEXITCODE -ne 0) { Fail "patch-unityengine failed." }
Move-Item (Join-Path $managed "UnityEngine_new.dll") (Join-Path $managed "UnityEngine.dll") -Force

Step "Patches 8,10-13/13: Assembly-CSharp.dll (UI, HUD, Lands, banners, wallet)"
& dotnet run --project (Join-Path $PSScriptRoot "tools\patch-assembly-csharp") -c Release -- $managed
if ($LASTEXITCODE -ne 0) { Fail "patch-assembly-csharp failed." }
Move-Item (Join-Path $managed "Assembly-CSharp_new.dll") (Join-Path $managed "Assembly-CSharp.dll") -Force

# ------------------------------------------------------------------- rebuild
Step "Rebuilding"
$unsigned = Join-Path $WorkDir "unsigned.apk"
& java -jar $apktool b $dec -o $unsigned
if ($LASTEXITCODE -ne 0) { Fail "apktool build failed." }

Step "Signing (v1+v2+v3, zipaligned)"
$signedDir = Join-Path $WorkDir "signed"
& java -jar $signer -a $unsigned -o $signedDir --allowResign
if ($LASTEXITCODE -ne 0) { Fail "signing failed." }

$produced = Join-Path $signedDir "unsigned-aligned-debugSigned.apk"
if (-not (Test-Path $produced)) { Fail "signed APK not produced." }
Copy-Item $produced (Join-Path $PSScriptRoot $OutApk) -Force

$final = Join-Path $PSScriptRoot $OutApk
Step "Done"
Write-Host ("  {0}  ({1:N0} bytes)" -f $final, (Get-Item $final).Length) -ForegroundColor Green
Write-Host "  Install with: adb install -r `"$final`"" -ForegroundColor Green
Write-Host ""
Write-Host "  Note: signed with a generated debug key, so your Play Store copy must be"
Write-Host "  uninstalled first. Reinstalling over this build keeps your saves."
