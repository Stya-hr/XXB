# Downloads recent update-capable GitCode releases for direct delta generation.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string] $CurrentVersion,
    [Parameter(Mandatory)]
    [ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')]
    [string] $Repository,
    [Parameter(Mandatory)]
    [string] $GitCodeToken,
    [ValidateRange(0, 10)]
    [int] $Count = 3
)

$ErrorActionPreference = 'Stop'
$artifactDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$downloadDirectory = Join-Path $artifactDirectory 'previous-packages'
$indexPath = Join-Path $artifactDirectory 'previous-packages.json'
$null = New-Item -ItemType Directory -Force -Path $downloadDirectory
$apiRoot = "https://api.gitcode.com/api/v5/repos/$Repository"
$apiHeaders = @{
    Authorization = "Bearer $GitCodeToken"
    Accept = 'application/json'
    'User-Agent' = 'XXB-release-workflow'
}

$current = [version]$CurrentVersion
$minimumBaseVersion = [version]'1.1.0'
$selected = [System.Collections.Generic.List[object]]::new()
$page = 1
$rateLimited = $false
while ($selected.Count -lt $Count) {
    try {
        $releases = @(
            Invoke-RestMethod -Uri "$apiRoot/releases?direction=desc&per_page=100&page=$page" `
                -Headers $apiHeaders
        )
    }
    catch {
        $statusCode = 0
        if ($_.Exception.Response) {
            $statusCode = [int]$_.Exception.Response.StatusCode
        }
        if ($statusCode -ne 429) { throw }
        Write-Warning 'GitCode Releases API rate limit reached; preparing a full-package-only release.'
        $rateLimited = $true
        break
    }
    if ($releases.Count -eq 0) { break }
    $page++

    foreach ($release in $releases) {
        if ($selected.Count -ge $Count) { break }
        if ($release.release_status -eq 'pre' -or $release.prerelease -or
            $release.tag_name -notmatch '^v(?<version>\d+\.\d+\.\d+)$') {
            continue
        }
        $baseVersion = $Matches.version
        if ([version]$baseVersion -lt $minimumBaseVersion) { continue }
        if ([version]$baseVersion -ge $current) { continue }

        $manifestAsset = @($release.assets | Where-Object name -EQ 'XXB-update.json')
        if ($manifestAsset.Count -ne 1) { continue }

        $releaseManifestPath = Join-Path $downloadDirectory "XXB-update-v$baseVersion.json"
        $encodedTag = [Uri]::EscapeDataString($release.tag_name)
        $encodedManifestName = [Uri]::EscapeDataString($manifestAsset[0].name)
        $manifestUrl = "$apiRoot/releases/$encodedTag/attach_files/$encodedManifestName/download"
        Invoke-WebRequest -Uri $manifestUrl `
            -OutFile $releaseManifestPath -UseBasicParsing
        $manifest = Get-Content -LiteralPath $releaseManifestPath -Raw | ConvertFrom-Json
        if ($manifest.schemaVersion -ne 1 -or $manifest.version -ne $baseVersion -or
            !$manifest.full -or !$manifest.full.name -or
            $manifest.full.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or
            $manifest.full.sizeBytes -le 0) {
            throw "Release v$baseVersion has an invalid update manifest."
        }

        $fullAsset = @($release.assets | Where-Object name -EQ $manifest.full.name)
        if ($fullAsset.Count -ne 1) {
            throw "Release v$baseVersion is missing its manifest-declared full package."
        }
        if ($fullAsset[0].size -ne $manifest.full.sizeBytes) {
            throw "Release v$baseVersion full package size does not match its update manifest."
        }

        $archivePath = Join-Path $downloadDirectory $manifest.full.name
        $encodedAssetName = [Uri]::EscapeDataString($manifest.full.name)
        $assetUrl = "$apiRoot/releases/$encodedTag/attach_files/$encodedAssetName/download"
        Invoke-WebRequest -Uri $assetUrl `
            -OutFile $archivePath -UseBasicParsing
        $archiveInfo = Get-Item -LiteralPath $archivePath
        if ($archiveInfo.Length -ne $manifest.full.sizeBytes) {
            throw "Downloaded v$baseVersion portable package has an unexpected size."
        }
        $actualHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
        if (!$actualHash.Equals($manifest.full.sha256, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Downloaded v$baseVersion portable package failed SHA-256 verification."
        }

        $extractDirectory = Join-Path $downloadDirectory "extract-v$baseVersion"
        $null = New-Item -ItemType Directory -Force -Path $extractDirectory
        Expand-Archive -LiteralPath $archivePath -DestinationPath $extractDirectory -Force
        $portableDirectory = Join-Path $extractDirectory 'XXB'
        $assemblyPath = Join-Path $portableDirectory 'app/XXB.dll'
        $updaterPath = Join-Path $portableDirectory 'XXB.Updater.exe'
        if (!(Test-Path -LiteralPath $assemblyPath -PathType Leaf) -or
            !(Test-Path -LiteralPath $updaterPath -PathType Leaf)) {
            throw "Release v$baseVersion is not an update-capable portable package."
        }

        $assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($assemblyPath).Version
        $extractedVersion = '{0}.{1}.{2}' -f $assemblyVersion.Major, $assemblyVersion.Minor,
            [Math]::Max($assemblyVersion.Build, 0)
        if ($extractedVersion -ne $baseVersion) {
            throw "Release v$baseVersion contains application version $extractedVersion."
        }

        $selected.Add([ordered]@{
            version = $baseVersion
            directory = $portableDirectory
        })
        Write-Host "已验证增量基线 v$baseVersion"
    }
}

[IO.File]::WriteAllText(
    $indexPath,
    (ConvertTo-Json -InputObject @($selected.ToArray()) -Depth 4),
    [Text.UTF8Encoding]::new($false))
Write-Host "已准备 $($selected.Count) 个历史增量基线。"
if ($rateLimited) {
    Write-Host '本次发布将使用完整包，不生成增量包。'
}
