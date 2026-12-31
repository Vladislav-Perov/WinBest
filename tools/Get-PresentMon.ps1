$ErrorActionPreference = 'Stop'
$folder = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$name = 'PresentMon-2.6.1-x64.exe'
$expected = '809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A'
$target = Join-Path $folder $name
if (Test-Path -LiteralPath $target) {
    if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $expected) { throw "Unexpected binary at $target" }
} else {
    $download = Join-Path $folder ([IO.Path]::GetRandomFileName())
    try {
        Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/GameTechDev/PresentMon/releases/download/v2.6.1/$name" -OutFile $download
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $expected) { throw 'PresentMon checksum mismatch' }
        Move-Item -LiteralPath $download -Destination $target
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    }
}
Write-Output "Verified $target"
