$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
$projectPath = Join-Path $repoRoot 'WiwiWidget\WiwiWidget.csproj'
$buildsDir = Join-Path $repoRoot 'builds'

$shortHash = (& git -C $repoRoot rev-parse --short=7 HEAD)
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($shortHash)) {
    throw 'Failed to resolve current Git commit hash.'
}
$shortHash = $shortHash.Trim()

$nearestTag = $null
$prevErrorPref = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
    $tagOutput = (& git -C $repoRoot describe --tags --abbrev=0 2>$null)
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($tagOutput)) {
        $nearestTag = $tagOutput.Trim()
    }
}
finally {
    $ErrorActionPreference = $prevErrorPref
}

$numericVersion = '1.0.0'
if ($nearestTag -and $nearestTag -match '^v?(\d+)(?:\.(\d+))?(?:\.(\d+))?') {
    $major = [int]$Matches[1]
    $minor = if ($Matches[2]) { [int]$Matches[2] } else { 0 }
    $patch = if ($Matches[3]) { [int]$Matches[3] } else { 0 }
    if ($major -lt 65535 -and $minor -lt 65535 -and $patch -lt 65535) {
        $numericVersion = "$major.$minor.$patch"
    }
}

$infoVersion = if ($nearestTag) { "$nearestTag+$shortHash" } else { $shortHash }
$stagingDir = Join-Path ([System.IO.Path]::GetTempPath()) ("wiwimessage-build-" + [Guid]::NewGuid().ToString('N'))

try {
    New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null
    New-Item -ItemType Directory -Force -Path $buildsDir | Out-Null

    & dotnet publish $projectPath `
        -c Release `
        -r win-x64 `
        --self-contained false `
        -p:PublishSingleFile=true `
        "-p:Version=$numericVersion" `
        "-p:InformationalVersion=$infoVersion" `
        -o $stagingDir

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    $sourceExe = Join-Path $stagingDir 'Wiwimessage.exe'
    if (-not (Test-Path $sourceExe)) {
        throw "Expected output not found: $sourceExe"
    }

    $targetExe = Join-Path $buildsDir "Wiwimessage-$shortHash.exe"
    Copy-Item -Path $sourceExe -Destination $targetExe -Force

    $item = Get-Item $targetExe
    $sizeText = if ($item.Length -ge 1MB) {
        "$([math]::Round($item.Length / 1MB, 2)) MB"
    } else {
        "$([math]::Round($item.Length / 1KB, 1)) KB"
    }

    Write-Host ""
    Write-Host "Built:           $($item.FullName)" -ForegroundColor Green
    Write-Host "Size:            $sizeText"
    Write-Host "ProductVersion:  $($item.VersionInfo.ProductVersion)"
}
finally {
    if (Test-Path $stagingDir) {
        Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
