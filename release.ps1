param(
    [Parameter(Mandatory = $true)]
    [string]$Version
)

$ErrorActionPreference = "Stop"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csproj = Join-Path $root "MyLang\MyLang.csproj"
$publishDir = Join-Path $root "dist\publish"
$issPath = Join-Path $root "installer\MyLang.iss"

# 1. csproj içindeki sürüm numarasını güncelle
$xml = [IO.File]::ReadAllText($csproj)
$xml = [regex]::Replace($xml, "<Version>[^<]+</Version>", "<Version>$Version</Version>")
[IO.File]::WriteAllText($csproj, $xml, (New-Object Text.UTF8Encoding $false))

# 2. Bağımsız (self-contained) win-x64 derle
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish başarısız oldu." }

# 3. Inno Setup ile Setup .exe üret
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) bulunamadı." }

& $iscc "/DMyAppVersion=$Version" "/DPublishDir=$publishDir" $issPath
if ($LASTEXITCODE -ne 0) { throw "Inno Setup derlemesi başarısız oldu." }

$setupExe = Join-Path $root "dist\MyLang-Setup-$Version.exe"
$mb = [math]::Round((Get-Item $setupExe).Length / 1MB, 1)
Write-Host "HAZIR: $setupExe ($mb MB)"
