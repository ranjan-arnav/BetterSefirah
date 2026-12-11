# Builds the Android app into the artifacts folder. It installs next to the official one.
# Needs a JDK (21 or later) in JAVA_HOME and the Android SDK, and uses the SDK in artifacts\toolchain if there is one.
$root = Split-Path $PSScriptRoot; $out = "$root\artifacts"; $toolchain = "$out\toolchain"
New-Item -ItemType Directory -Force "$out\tmp" | Out-Null
if (Test-Path "$toolchain\android-sdk") {
    $env:ANDROID_HOME = $env:ANDROID_SDK_ROOT = "$toolchain\android-sdk"
    $env:GRADLE_USER_HOME = "$toolchain\gradle"; $env:ANDROID_USER_HOME = "$toolchain\gradle\android"
    $env:TEMP = $env:TMP = "$out\tmp"
}
# Gradle can't open its socket when the path of the temporary folder is long or has unusual characters.
$env:JAVA_TOOL_OPTIONS = "-Djdk.net.unixdomain.tmpdir=$out\tmp"
if (-not $env:JAVA_HOME) {
    $settings = cmd /c 'java -XshowSettings:properties -version 2>&1' | Out-String
    if ($settings -notmatch 'java\.home = (.+)') { throw 'No JDK was found. Set JAVA_HOME.' }
    $env:JAVA_HOME = $Matches[1].Trim()
}

$log = "$out\android-build.log"
Push-Location "$root\android"
cmd /c ".\gradlew.bat --no-daemon --console=plain :app:assembleLocal > `"$log`" 2>&1"; $code = $LASTEXITCODE
Pop-Location
if ($code -ne 0) { Select-String '^e: |went wrong' $log -Context 0, 3 | Select-Object -First 12; throw "The build failed. See $log." }
Copy-Item "$root\android\app\build\outputs\apk\local\app-local.apk" "$out\Sefirah-Local-android.apk" -Force
"$out\Sefirah-Local-android.apk"
