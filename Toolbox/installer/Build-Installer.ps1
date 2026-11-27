[CmdletBinding()]
param(
    [string]$PublishDirectory,
    [string]$IsccPath,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$toolboxRoot = Split-Path -Parent $PSScriptRoot
[xml]$projectXml = Get-Content -LiteralPath (Join-Path $toolboxRoot 'Toolbox.csproj') -Raw
$versionNode = $projectXml.SelectSingleNode('/Project/PropertyGroup/Version')
if ($null -eq $versionNode) { throw 'Toolbox.csproj does not define a release Version.' }
$appVersion = $versionNode.InnerText.Trim()
if ($appVersion -notmatch '^\d+\.\d+\.\d+(?:\.\d+)?$') { throw ('Invalid release Version in Toolbox.csproj: ' + $appVersion) }
$releaseName = 'OrbitToolbox-' + $appVersion
if (-not $PublishDirectory) { $PublishDirectory = Join-Path $toolboxRoot ('release\' + $releaseName + '-kvm') }
if (-not $IsccPath) { $IsccPath = Join-Path $toolboxRoot 'build\installer-tools\InnoSetup\ISCC.exe' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $toolboxRoot 'release' }
$PublishDirectory = [IO.Path]::GetFullPath($PublishDirectory)
$IsccPath = [IO.Path]::GetFullPath($IsccPath)
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)

# Do not publish, install, launch the application, modify shortcuts, or package user state.
$requiredFiles = @(
    'OrbitToolbox.exe', 'README.md', 'KvmSetup.md',
    'tools\7zip\7z.exe', 'tools\7zip\7z.dll',
    'tools\7zip\License.txt', 'tools\7zip\copying.txt',
    'tools\7zip\unRarLicense.txt', 'tools\7zip\distribution.json'
)
foreach ($relativePath in $requiredFiles) {
    $requiredPath = Join-Path $PublishDirectory $relativePath
    if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
        throw "Required release file missing: $requiredPath. Prepare the verified self-contained release first."
    }
}
$sourceArchives = @(Get-ChildItem -LiteralPath (Join-Path $PublishDirectory 'tools\7zip\source') -File -ErrorAction Stop)
if ($sourceArchives.Count -eq 0) { throw 'The bundled 7-Zip source archive is missing.' }
if (-not (Test-Path -LiteralPath $IsccPath -PathType Leaf)) { throw "Inno Setup compiler not found: $IsccPath" }
$toolRoot = Join-Path $PublishDirectory 'tools\7zip'
$toolFiles = @(Get-ChildItem -LiteralPath $toolRoot -File -Recurse)
$badToolFiles = @($toolFiles | Where-Object { $_.Name -match '(?i)(pair|secret|credential|settings|kvm|\.log$|\.db$|\.lock$)' })
if ($badToolFiles.Count -gt 0) { throw 'Unexpected state-like files exist in tools/7zip; inspect the release before packaging.' }

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$installerScript = Join-Path $PSScriptRoot 'OrbitToolbox.iss'
$compilerLog = Join-Path $OutputDirectory ($releaseName + '-Setup-build.log')
$compilerErrorLog = Join-Path $OutputDirectory ($releaseName + '-Setup-build-errors.log')
$compilerArguments = @(
    ('/DAppVersion=' + $appVersion),
    ('/DPublishDir="' + $PublishDirectory + '"'),
    ('/DSetupOutputDir="' + $OutputDirectory + '"'),
    ('"' + $installerScript + '"')
)
$compilerProcess = Start-Process -FilePath $IsccPath -ArgumentList $compilerArguments -WorkingDirectory $PSScriptRoot -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput $compilerLog -RedirectStandardError $compilerErrorLog
if (Test-Path -LiteralPath $compilerLog) { Get-Content -LiteralPath $compilerLog -Raw | Write-Output }
if (Test-Path -LiteralPath $compilerErrorLog) { Get-Content -LiteralPath $compilerErrorLog -Raw | Write-Output }
if ($compilerProcess.ExitCode -ne 0) { throw ('ISCC failed with exit code ' + $compilerProcess.ExitCode) }
$setupPath = Join-Path $OutputDirectory ($releaseName + '-Setup-x64.exe')
if (-not (Test-Path -LiteralPath $setupPath -PathType Leaf)) { throw 'The compiler did not create the expected setup file.' }
$setupHash = Get-FileHash -LiteralPath $setupPath -Algorithm SHA256
$hashLine = $setupHash.Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($setupPath)
[IO.File]::WriteAllText(($setupPath + '.sha256'), ($hashLine + [Environment]::NewLine), [Text.Encoding]::ASCII)
Write-Output ('Installer: ' + $setupPath)
Write-Output ('SHA256: ' + $setupHash.Hash.ToLowerInvariant())
