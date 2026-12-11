[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [switch]$NoArchive
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $PSScriptRoot 'dist'
}

$frameworkDirectory = @('Framework64', 'Framework') |
    ForEach-Object { Join-Path $env:windir "Microsoft.NET\$_\v4.0.30319" } |
    Where-Object { Test-Path -LiteralPath (Join-Path $_ 'csc.exe') -PathType Leaf } |
    Select-Object -First 1

if (-not $frameworkDirectory) {
    throw 'The Windows .NET Framework 4.8 compiler could not be found.'
}

$sourceDirectory = Join-Path $PSScriptRoot 'src'
$assetDirectory = Join-Path $PSScriptRoot 'packaging'
$sources = @(Get-ChildItem -LiteralPath $sourceDirectory -Filter '*.cs' -File | Sort-Object Name)
$views = @(Get-ChildItem -LiteralPath $sourceDirectory -Filter '*.xaml' -File | Sort-Object Name)
$references = @(
    'WPF\PresentationCore.dll',
    'WPF\PresentationFramework.dll',
    'WPF\WindowsBase.dll',
    'System.IO.Compression.dll',
    'System.IO.Compression.FileSystem.dll',
    'System.Net.Http.dll',
    'System.Runtime.Serialization.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll',
    'System.Xaml.dll',
    'System.Xml.Linq.dll'
)

if ($sources.Count -eq 0 -or -not (Test-Path -LiteralPath (Join-Path $sourceDirectory 'MainWindow.xaml') -PathType Leaf)) {
    throw 'The application source or main window is missing.'
}

$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$null = [IO.Directory]::CreateDirectory($OutputDirectory)
$executable = Join-Path $OutputDirectory 'SundayStack.exe'
$archive = Join-Path $OutputDirectory 'SundayStack-Windows.zip'

$compilerArguments = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/langversion:5',
    '/codepage:65001',
    '/utf8output',
    '/optimize+',
    "/out:$executable",
    "/win32manifest:$(Join-Path $assetDirectory 'SundayStack.manifest')",
    "/win32icon:$(Join-Path $assetDirectory 'SundayStack.ico')"
)
$compilerArguments += $references | ForEach-Object { "/reference:$(Join-Path $frameworkDirectory $_)" }
$compilerArguments += $views | ForEach-Object { "/resource:$($_.FullName),StudyDesk.$($_.Name)" }
$compilerArguments += $sources | ForEach-Object { $_.FullName }

& (Join-Path $frameworkDirectory 'csc.exe') @compilerArguments
if ($LASTEXITCODE -ne 0) {
    throw "Sunday Stack failed to build (compiler exit code $LASTEXITCODE)."
}
Write-Output "Built $executable"

if (-not $NoArchive) {
    $packageFiles = @($executable)
    $readme = Join-Path $PSScriptRoot 'README.md'
    if (Test-Path -LiteralPath $readme -PathType Leaf) {
        $packageFiles += $readme
    }
    Compress-Archive -LiteralPath $packageFiles -DestinationPath $archive -CompressionLevel Optimal -Force
    Write-Output "Packaged $archive"
}
