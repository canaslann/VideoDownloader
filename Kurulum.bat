@echo off
setlocal DisableDelayedExpansion
set "VIDEODOWNLOADER_FFMPEG_SETUP=%~f0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -Command "$parts=[IO.File]::ReadAllText($env:VIDEODOWNLOADER_FFMPEG_SETUP) -split '(?m)^:FFMPEG_POWERSHELL\r?$',2; if($parts.Count -ne 2){exit 1}; & ([ScriptBlock]::Create($parts[1]))"
set "SETUP_EXIT=%ERRORLEVEL%"
echo.
pause
exit /b %SETUP_EXIT%

:FFMPEG_POWERSHELL
$ErrorActionPreference = 'Stop'
$setupFolder = [IO.Path]::GetDirectoryName($env:VIDEODOWNLOADER_FFMPEG_SETUP)
$app = Join-Path $setupFolder 'VideoDownloader.exe'
$bin = Join-Path $setupFolder 'ffmpeg\bin'
$names = 'ffmpeg.exe', 'ffprobe.exe'
$release = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials'
$tar = Join-Path $env:SystemRoot 'System32\tar.exe'
$work = $null

function Test-FFmpeg([string]$folder) {
    if ([string]::IsNullOrWhiteSpace($folder)) { return $false }
    foreach ($name in $names) {
        $file = Get-Item -LiteralPath ([IO.Path]::Combine($folder, $name)) -ErrorAction SilentlyContinue
        if ($null -eq $file -or $file.PSIsContainer -or $file.Length -eq 0) { return $false }
    }
    return $true
}

function Save-ReleaseFile([string]$url, [string]$path, [string]$name = 'FFmpeg') {
    $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
    & $curl --fail --location --retry 2 --proto '=https' --proto-redir '=https' --connect-timeout 15 --max-time 900 --progress-bar --output $path $url
    if ($LASTEXITCODE -ne 0) { throw "$name indirilemedi (curl $LASTEXITCODE)." }
}

function Receive-VerifiedArchive([string]$extension) {
    $url = $release + '.' + $extension
    $archivePath = Join-Path $work ('ffmpeg.' + $extension)
    $hashPath = $archivePath + '.sha256'

    Write-Host "FFmpeg indiriliyor ($extension)..."
    Save-ReleaseFile ($url + '.sha256') $hashPath
    Save-ReleaseFile $url $archivePath

    Write-Host 'Indirilen dosya dogrulaniyor...'
    $checksum = [regex]::Match([IO.File]::ReadAllText($hashPath), '^\s*([0-9a-fA-F]{64})(?:\s|$)')
    $hasher = [Security.Cryptography.SHA256]::Create()
    try {
        $archiveStream = [IO.File]::OpenRead($archivePath)
        try { $actual = [BitConverter]::ToString($hasher.ComputeHash($archiveStream)).Replace('-', '') }
        finally { $archiveStream.Dispose() }
    }
    finally { $hasher.Dispose() }
    if (-not $checksum.Success -or $actual -ne $checksum.Groups[1].Value) {
        throw 'FFmpeg arsivinin dogrulamasi basarisiz. BAT dosyasini yeniden calistir.'
    }
    return $archivePath
}

function Expand-ZipArchive([string]$archivePath, [string]$stage) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Add-Type -AssemblyName System.IO.Compression
    $null = [IO.Directory]::CreateDirectory($stage)
    $archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
    try {
        foreach ($name in $names) {
            $pattern = '^(?:[^/]+/)?bin/' + [regex]::Escape($name) + '$'
            $entries = @($archive.Entries | Where-Object { $_.Length -gt 0 -and $_.FullName -match $pattern })
            if ($entries.Count -ne 1) { throw "FFmpeg arsivinde $name bulunamadi." }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entries[0], (Join-Path $stage $name))
        }
    }
    finally {
        $archive.Dispose()
    }
}

function Expand-SevenZipArchive([string]$archivePath, [string]$stage) {
    $entries = @(& $tar -tf $archivePath)
    if ($LASTEXITCODE -ne 0) { throw 'Windows tar 7z arsivini okuyamadi.' }
    $selected = foreach ($name in $names) {
        $pattern = '^ffmpeg-[A-Za-z0-9._-]+/bin/' + [regex]::Escape($name) + '$'
        $matching = @($entries | Where-Object { $_ -match $pattern })
        if ($matching.Count -ne 1) { throw "FFmpeg arsivinde $name bulunamadi." }
        $matching[0]
    }
    $null = [IO.Directory]::CreateDirectory($stage)
    & $tar -xf $archivePath -C $stage --strip-components 2 -- @selected
    if ($LASTEXITCODE -ne 0 -or -not (Test-FFmpeg $stage)) { throw '7z arsivi acilamadi.' }
}

function Install-YouTubeTools {
    $folder = Join-Path $setupFolder 'youtube-tools'
    $downloader = Join-Path $folder 'yt-dlp.exe'
    $deno = Join-Path $folder 'deno.exe'
    $node = Get-Command node.exe -All -CommandType Application -ErrorAction SilentlyContinue |
        Where-Object { [Diagnostics.FileVersionInfo]::GetVersionInfo($_.Source).FileMajorPart -ge 22 } |
        Select-Object -First 1
    $needDeno = -not [IO.File]::Exists($deno) -and $null -eq $node
    if ([IO.File]::Exists($downloader) -and -not $needDeno) {
        if ($null -ne $node -and -not [IO.File]::Exists($deno)) { Write-Host 'Mevcut Node.js kullanilacak.' }
        Write-Host 'YouTube araclari zaten hazir.'
        return
    }

    $stage = Join-Path $setupFolder ('.youtube-kurulum-' + [Guid]::NewGuid().ToString('N'))
    try {
        $null = [IO.Directory]::CreateDirectory($stage)
        $null = [IO.Directory]::CreateDirectory($folder)

        if (-not [IO.File]::Exists($downloader)) {
            $baseUrl = 'https://github.com/yt-dlp/yt-dlp/releases/latest/download'
            $download = Join-Path $stage 'yt-dlp.exe'
            $sums = Join-Path $stage 'SHA2-256SUMS'
            Write-Host 'YouTube video araci indiriliyor (yt-dlp)...'
            Save-ReleaseFile ($baseUrl + '/SHA2-256SUMS') $sums 'yt-dlp'
            Save-ReleaseFile ($baseUrl + '/yt-dlp.exe') $download 'yt-dlp'
            $expected = [regex]::Match([IO.File]::ReadAllText($sums), '(?m)^([a-fA-F0-9]{64})[ \t]+\*?yt-dlp\.exe\r?$')
            if (-not $expected.Success -or (Get-FileHash -LiteralPath $download).Hash -ne $expected.Groups[1].Value) {
                throw 'yt-dlp dosyasinin dogrulamasi basarisiz.'
            }
            Move-Item -LiteralPath $download -Destination $downloader -Force
        }

        if ($needDeno) {
            $baseUrl = 'https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip'
            $archivePath = Join-Path $stage 'deno.zip'
            $sum = Join-Path $stage 'deno.sha256sum'
            Write-Host 'YouTube calisma ortami indiriliyor (Deno)...'
            Save-ReleaseFile ($baseUrl + '.sha256sum') $sum 'Deno'
            Save-ReleaseFile $baseUrl $archivePath 'Deno'
            $expected = [regex]::Match([IO.File]::ReadAllText($sum), '^\s*([a-fA-F0-9]{64})(?:\s|$)')
            if (-not $expected.Success -or (Get-FileHash -LiteralPath $archivePath).Hash -ne $expected.Groups[1].Value) {
                throw 'Deno arsivinin dogrulamasi basarisiz.'
            }
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            Add-Type -AssemblyName System.IO.Compression
            $archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
            $binary = Join-Path $stage 'deno.exe'
            try {
                $entry = $archive.GetEntry('deno.exe')
                if ($null -eq $entry -or $entry.Length -eq 0) { throw 'Arsivde deno.exe bulunamadi.' }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $binary)
            }
            finally { $archive.Dispose() }
            Move-Item -LiteralPath $binary -Destination $deno -Force
        }

        Write-Host 'YouTube araclari hazir.'
    }
    catch {
        throw ('YouTube kurulumu tamamlanamadi. ' + $_.Exception.Message)
    }
    finally {
        if ([IO.Path]::GetDirectoryName($stage) -eq $setupFolder -and [IO.Directory]::Exists($stage)) {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

try {
    if (-not (Test-Path -LiteralPath $app -PathType Leaf)) {
        throw 'Bu BAT dosyasini VideoDownloader.exe ile ayni klasore koyup tekrar calistir.'
    }

    $locations = @($setupFolder, $bin, (Join-Path $setupFolder 'bin'))
    $locations += $env:PATH -split ';' | ForEach-Object { $_.Trim().Trim('"') }
    foreach ($location in $locations) {
        if (Test-FFmpeg $location) {
            Write-Host 'FFmpeg zaten hazir.'
            Install-YouTubeTools
            exit 0
        }
    }

    $work = Join-Path $setupFolder ('.ffmpeg-kurulum-' + [Guid]::NewGuid().ToString('N'))
    $null = [IO.Directory]::CreateDirectory($work)
    $stage = $null
    if ([IO.File]::Exists($tar)) {
        $archivePath = Receive-VerifiedArchive '7z'
        $candidate = Join-Path $work '7z-bin'
        try {
            Expand-SevenZipArchive $archivePath $candidate
            $stage = $candidate
        }
        catch {
            Write-Host '7z acilamadi. ZIP paketi ile devam ediliyor...'
        }
    }
    if ($null -eq $stage) {
        $stage = Join-Path $work 'zip-bin'
        $archivePath = Receive-VerifiedArchive 'zip'
        Expand-ZipArchive $archivePath $stage
    }

    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($bin))
    try {
        [IO.Directory]::Move($stage, $bin)
    }
    catch [IO.IOException] {
        if (-not [IO.Directory]::Exists($bin)) { throw }
        foreach ($name in $names) {
            $source = Join-Path $stage $name
            $target = Join-Path $bin $name
            if ([IO.File]::Exists($target)) {
                if ((Get-Item -LiteralPath $target).Length -eq 0) {
                    [IO.File]::Replace($source, $target, [NullString]::Value)
                }
            }
            else {
                try { [IO.File]::Move($source, $target) }
                catch [IO.IOException] { if (-not [IO.File]::Exists($target)) { throw } }
            }
        }
    }

    if (-not (Test-FFmpeg $bin)) { throw 'FFmpeg dosyalari kurulum klasorune yazilamadi.' }
    Write-Host 'FFmpeg hazir. Konum: ffmpeg\bin'
    Install-YouTubeTools
    exit 0
}
catch {
    Write-Host ('Hata: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
finally {
    if ($work -and [IO.Path]::GetDirectoryName($work) -eq $setupFolder -and [IO.Directory]::Exists($work)) {
        [IO.Directory]::Delete($work, $true)
    }
}
