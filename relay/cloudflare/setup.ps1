# Puts the relay on your own free Cloudflare account and prints the code to paste into both apps.
# Running it again updates the relay and keeps the same code.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$env:WRANGLER_SEND_METRICS = 'false'
$codeFile = Join-Path $PSScriptRoot '.relay-code.txt'
$outputFile = Join-Path ([IO.Path]::GetTempPath()) "sefirah-relay-$PID.ndjson"

function Invoke-Wrangler {
    # cmd keeps Windows PowerShell from treating wrangler's progress messages as errors.
    & cmd.exe /d /c npx.cmd --yes wrangler@4.100.0 @args
    if ($LASTEXITCODE -ne 0) { throw "wrangler $($args[0]) failed." }
}

if (-not (Get-Command npx.cmd -ErrorAction SilentlyContinue)) { throw 'Install Node.js 22 or later first: https://nodejs.org' }

if (Test-Path $codeFile) {
    $token = ((Get-Content $codeFile -Raw).Trim() -split '#', 2)[1]
} else {
    $bytes = New-Object byte[] 32
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    $random.GetBytes($bytes)
    $random.Dispose()
    $token = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

$account = & cmd.exe /d /c 'npx.cmd --yes wrangler@4.100.0 whoami 2>&1' | Out-String
if ($account -match 'You are logged in') {
    Write-Host "`n1/3  Already signed in to Cloudflare." -ForegroundColor Cyan
} else {
    Write-Host "`n1/3  Sign in to Cloudflare in the browser window that opens." -ForegroundColor Cyan
    # Only what deploying the relay needs. By default wrangler asks for nearly every Cloudflare product.
    Invoke-Wrangler login --scopes account:read user:read workers_scripts:write
}

Write-Host "`n2/3  Deploying the relay." -ForegroundColor Cyan
$env:WRANGLER_OUTPUT_FILE_PATH = $outputFile
try {
    Invoke-Wrangler deploy
    $url = Get-Content $outputFile | ForEach-Object { $_ | ConvertFrom-Json } |
        Where-Object { $_.type -eq 'deploy' } | ForEach-Object { $_.targets } |
        Where-Object { $_ -like '*.workers.dev*' } | Select-Object -First 1
} finally {
    Remove-Item Env:WRANGLER_OUTPUT_FILE_PATH
    Remove-Item $outputFile -ErrorAction SilentlyContinue
}
if (-not $url) { throw 'The relay was deployed, but its workers.dev address was not reported.' }

Write-Host "`n3/3  Storing the relay's secret." -ForegroundColor Cyan
$secretFile = Join-Path $PSScriptRoot '.relay-secret.json'
try {
    # A file, because piping from PowerShell can add characters to the token.
    [IO.File]::WriteAllText($secretFile, (@{ RELAY_TOKEN = $token } | ConvertTo-Json))
    Invoke-Wrangler secret bulk .relay-secret.json
} finally {
    Remove-Item $secretFile -ErrorAction SilentlyContinue
}

$relayHost = ($url -replace '^https?://', '').Trim('/')
$code = "wss://$relayHost/sefirah#$token"
Set-Content -Path $codeFile -Value $code -Encoding ASCII
Set-Clipboard -Value $code

Write-Host "`nYour relay code (copied to the clipboard, keep it private):`n" -ForegroundColor Green
Write-Host $code
Write-Host "`nPaste it into both apps. It is also saved in $codeFile"
