# Builds and signs the Windows app. The package and its certificate end up in the artifacts folder.
# Needs the .NET 10 SDK, and uses the one in artifacts\toolchain if there is one.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot; $out = "$root\artifacts"; $toolchain = "$out\toolchain"
New-Item -ItemType Directory -Force "$out\tmp", "$out\signing" | Out-Null
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $dotnet = 'dotnet'; $nuget = "$env:USERPROFILE\.nuget\packages"
if ($env:NUGET_PACKAGES) { $nuget = $env:NUGET_PACKAGES }
if (Test-Path "$toolchain\dotnet\dotnet.exe") {
    $dotnet = "$toolchain\dotnet\dotnet.exe"; $env:DOTNET_ROOT = "$toolchain\dotnet"
    $nuget = $env:NUGET_PACKAGES = "$toolchain\nuget"; $env:TEMP = $env:TMP = "$out\tmp"
}

$project = "$root\src\Sefirah\Sefirah.csproj"; $log = "$out\windows-build.log"
$target = '-c', 'Release', '-f', 'net10.0-windows10.0.26100', '-p:Platform=x64', '-p:RuntimeIdentifier=win-x64'
# Windows PowerShell takes whatever a program writes to its error stream for a failure.
$ErrorActionPreference = 'Continue'
& $dotnet restore $project '-p:Platform=x64' '-p:RuntimeIdentifier=win-x64' --nologo *> $log
$tools = Get-ChildItem "$nuget\microsoft.windows.sdk.buildtools\*\bin\*\x64\signtool.exe" | Sort-Object FullName | Select-Object -Last 1 -ExpandProperty DirectoryName
if (-not $tools) { throw "The Windows SDK build tools were not restored. See $log." }
& $dotnet build $project @target '-p:GenerateAppxPackageOnBuild=true' '-p:AppxBundle=Never' "-p:SefirahMrmSupportDll=$tools\mrmsupport.dll" "-p:AppxPackageDir=$out\packages\" --nologo '-clp:ErrorsOnly;Summary' *> $log
if ($LASTEXITCODE -ne 0) { Select-String 'error' $log | Select-Object -First 12 -ExpandProperty Line; throw "The build failed. See $log." }
$ErrorActionPreference = 'Stop'

$identity = ([xml](Get-Content "$root\src\Sefirah\Package.appxmanifest")).Package.Identity
$package = "$out\Sefirah-Local-x64.msix"
Copy-Item "$out\packages\Sefirah_$($identity.Version)_x64_Test\Sefirah_$($identity.Version)_x64.msix" $package -Force

# Updates only install over an app that was signed with the same certificate, so it is kept.
$pfx = "$out\signing\Sefirah-Local.pfx"; $passwordFile = "$out\signing\password.txt"
if (-not (Test-Path $pfx)) {
    $password = [guid]::NewGuid().ToString('N'); [IO.File]::WriteAllText($passwordFile, $password)
    $certificate = New-SelfSignedCertificate -Type Custom -Subject $identity.Publisher -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My `
        -NotAfter (Get-Date).AddYears(10) -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'
    Export-PfxCertificate $certificate $pfx -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
    Export-Certificate $certificate "$out\Sefirah-Local.cer" | Out-Null
    Remove-Item $certificate.PSPath
}
& "$tools\signtool.exe" sign /q /fd SHA256 /f $pfx /p ([IO.File]::ReadAllText($passwordFile)) $package
if ($LASTEXITCODE -ne 0) { throw 'The package could not be signed.' }
"$($identity.Name) $($identity.Version): $package"
