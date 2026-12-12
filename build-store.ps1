[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[A-Za-z0-9.-]{3,50}$')]
    [string]$PackageName,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$Publisher,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$PublisherDisplayName,

    [ValidateNotNullOrEmpty()]
    [string]$DisplayName = 'Sunday Stack',

    [ValidatePattern('^\d+\.\d+\.\d+\.\d+$')]
    [string]$Version,

    [ValidateSet('x64')]
    [string]$Architecture = 'x64',

    [string]$MakeAppxPath,
    [switch]$StageOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Find-MakeAppx {
    $command = Get-Command 'makeappx.exe' -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($command) { return $command.Source }

    $kitRegistry = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' `
        -Name KitsRoot10 -ErrorAction SilentlyContinue
    $kitRoots = @()
    if ($kitRegistry) { $kitRoots += $kitRegistry.KitsRoot10 }
    if (${env:ProgramFiles(x86)}) { $kitRoots += (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10') }
    if ($env:ProgramFiles) { $kitRoots += (Join-Path $env:ProgramFiles 'Windows Kits\10') }

    $binaryRoots = @($kitRoots | Select-Object -Unique | ForEach-Object { Join-Path $_ 'bin' })
    $nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    $buildToolsRoot = Join-Path $nugetRoot 'microsoft.windows.sdk.buildtools'
    $binaryRoots += @(Get-ChildItem -LiteralPath $buildToolsRoot -Directory -ErrorAction SilentlyContinue |
        Where-Object Name -Match '^\d+\.\d+\.\d+\.\d+$' |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName 'bin' })

    $toolArchitectures = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { @('arm64', 'x64', 'x86') } else { @('x64', 'x86') }
    foreach ($root in $binaryRoots) {
        if (-not (Test-Path -LiteralPath $root -PathType Container)) { continue }
        $versions = @(Get-ChildItem -LiteralPath $root -Directory |
            Where-Object Name -Match '^\d+\.\d+\.\d+\.\d+$' |
            Sort-Object { [version]$_.Name } -Descending |
            ForEach-Object FullName)
        foreach ($versionDirectory in ($versions + $root)) {
            foreach ($toolArchitecture in $toolArchitectures) {
                $candidate = Join-Path $versionDirectory "$toolArchitecture\makeappx.exe"
                if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
            }
        }
    }
}

function Assert-PackageContents {
    param([string]$PackagePath)

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        $names = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
        foreach ($filename in @('[Content_Types].xml', 'AppxBlockMap.xml', 'AppxManifest.xml', 'SundayStack.exe',
            'Assets/StoreLogo.png', 'Assets/Square44x44Logo.png', 'Assets/Square150x150Logo.png')) {
            if ($names -cnotcontains $filename) { throw "The MSIX is missing $filename." }
        }
        if ($names -icontains 'AppxSignature.p7x') {
            throw 'Expected an unsigned Microsoft Store submission package.'
        }
        $manifestReader = [IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
        try { [xml]$packedManifest = $manifestReader.ReadToEnd() }
        finally { $manifestReader.Dispose() }
        $packedIdentity = $packedManifest.Package.Identity
        if ($packedIdentity.Name -cne $PackageName -or $packedIdentity.Publisher -cne $Publisher -or
            $packedIdentity.Version -cne $Version -or $packedIdentity.ProcessorArchitecture -cne $Architecture -or
            $packedManifest.Package.Properties.PublisherDisplayName -cne $PublisherDisplayName) {
            throw 'The packaged manifest identity differs from the supplied Partner Center identity.'
        }
    } finally {
        $zip.Dispose()
    }
}

if ([string]::IsNullOrWhiteSpace($Publisher) -or [string]::IsNullOrWhiteSpace($PublisherDisplayName) -or
    [string]::IsNullOrWhiteSpace($DisplayName)) {
    throw 'Enter the exact Publisher, Publisher Display Name, and reserved app display name from Partner Center.'
}
$null = [Security.Cryptography.X509Certificates.X500DistinguishedName]::new($Publisher)
if ($Publisher.Contains('OID.2.25.311729368913984317654407730594956997722=')) {
    throw 'Use the Partner Center Publisher value for Store signing.'
}

if (-not $StageOnly) {
    if ($MakeAppxPath) {
        $MakeAppxPath = (Resolve-Path -LiteralPath $MakeAppxPath).ProviderPath
        if (-not (Test-Path -LiteralPath $MakeAppxPath -PathType Leaf)) { throw 'MakeAppxPath must specify MakeAppx.exe.' }
    } else {
        $MakeAppxPath = Find-MakeAppx
        if (-not $MakeAppxPath) {
            throw 'MakeAppx.exe was not found. Use the Windows SDK or pass -MakeAppxPath to the Microsoft.Windows.SDK.BuildTools copy.'
        }
    }
}

$storeSource = Join-Path $PSScriptRoot 'packaging\store'
$destination = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'dist\store'))
$null = [IO.Directory]::CreateDirectory($destination)
$workDirectory = Join-Path $destination ('stage-' + [guid]::NewGuid().ToString('N'))
$staging = Join-Path $workDirectory 'package'
$null = [IO.Directory]::CreateDirectory($staging)
$keepStaging = $false

try {
    & (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $staging -NoArchive
    if (-not $Version) {
        $Version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $staging 'SundayStack.exe')).FileVersion
    }
    $packageVersion = [version]$Version
    if ($packageVersion.Major -lt 1 -or $packageVersion.Build -lt 0 -or $packageVersion.Revision -ne 0 -or
        @($packageVersion.Major, $packageVersion.Minor, $packageVersion.Build | Where-Object { $_ -gt 65535 }).Count -gt 0) {
        throw 'Choose a Store version with a nonzero major, parts no greater than 65535, and a final part of 0.'
    }
    $Version = $packageVersion.ToString(4)

    $assets = Join-Path $staging 'Assets'
    $null = [IO.Directory]::CreateDirectory($assets)
    foreach ($logo in @('StoreLogo.png', 'Square44x44Logo.png', 'Square150x150Logo.png')) {
        Copy-Item -LiteralPath (Join-Path $storeSource "Assets\$logo") -Destination $assets
    }

    [xml]$manifest = Get-Content -LiteralPath (Join-Path $storeSource 'AppxManifest.template.xml') -Raw
    $manifest.Package.Identity.SetAttribute('Name', $PackageName)
    $manifest.Package.Identity.SetAttribute('Publisher', $Publisher)
    $manifest.Package.Identity.SetAttribute('ProcessorArchitecture', $Architecture)
    $manifest.Package.Identity.SetAttribute('Version', $Version)
    $manifest.Package.Properties.DisplayName = $DisplayName
    $manifest.Package.Properties.PublisherDisplayName = $PublisherDisplayName
    $namespaces = [Xml.XmlNamespaceManager]::new($manifest.NameTable)
    $namespaces.AddNamespace('appx', $manifest.DocumentElement.NamespaceURI)
    $namespaces.AddNamespace('uap', 'http://schemas.microsoft.com/appx/manifest/uap/windows10')
    $visuals = $manifest.SelectSingleNode('/appx:Package/appx:Applications/appx:Application/uap:VisualElements', $namespaces)
    $visuals.SetAttribute('DisplayName', $DisplayName)
    $manifest.Save((Join-Path $staging 'AppxManifest.xml'))

    if ($StageOnly) {
        $keepStaging = $true
        Write-Output "Staged package files at $staging"
        return
    }

    $temporaryPackage = Join-Path $workDirectory 'SundayStack.msix'
    & $MakeAppxPath pack /d $staging /p $temporaryPackage /h SHA256
    if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed (exit code $LASTEXITCODE)." }
    Assert-PackageContents -PackagePath $temporaryPackage

    $packagePath = Join-Path $destination "${PackageName}_${Version}_${Architecture}.msix"
    Move-Item -LiteralPath $temporaryPackage -Destination $packagePath -Force
    Write-Output "Built unsigned Store package $packagePath"
} finally {
    if (-not $keepStaging -and (Test-Path -LiteralPath $workDirectory -PathType Container)) {
        $resolvedWorkPath = (Resolve-Path -LiteralPath $workDirectory).ProviderPath
        $scopedRoot = (Resolve-Path -LiteralPath $destination).ProviderPath.TrimEnd('\') + '\'
        if ($resolvedWorkPath.StartsWith($scopedRoot, [StringComparison]::OrdinalIgnoreCase) -and
            [IO.Path]::GetFileName($resolvedWorkPath) -match '^stage-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $resolvedWorkPath -Recurse -Force
        }
    }
}
