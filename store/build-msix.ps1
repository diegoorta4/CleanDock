<#
  Builds the MSIX package for the Microsoft Store: store\out\CleanDock_<version>_<arch>.msix

    powershell -ExecutionPolicy Bypass -File store\build-msix.ps1            # x64, unsigned: this is the one to upload
    powershell -ExecutionPolicy Bypass -File store\build-msix.ps1 -Arch arm64
    powershell -ExecutionPolicy Bypass -File store\build-msix.ps1 -Sign      # signed with a test certificate, to install it on this PC

  Needs the Windows SDK tools (makeappx, makepri, signtool): the Windows SDK, or the NuGet package
  Microsoft.Windows.SDK.BuildTools in the NuGet cache. The Store signs the package itself, so -Sign is only for trying it here.
#>
param(
    [ValidateSet("x64", "arm64")] [string]$Arch = "x64",
    [switch]$Sign
)
$ErrorActionPreference = "Stop"
$store = $PSScriptRoot
$repo = Split-Path $store
$project = Join-Path $repo "src\CleanDock\CleanDock.csproj"

# The identity Partner Center gives the app.
$id = Get-Content (Join-Path $store "identity.json") -Raw | ConvertFrom-Json
foreach ($field in "Name", "Publisher", "PublisherDisplayName") {
    if ($id.$field -like "PASTE*") { throw "Fill in $field in store\identity.json with the value from Partner Center (Product identity)." }
}

# The version comes from the project; the Store wants four numbers ending in 0.
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$packageVersion = "$version.0"

function Find-Tool([string]$name) {
    $roots = @("${env:ProgramFiles(x86)}\Windows Kits\10\bin", "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools")
    $found = foreach ($root in $roots) {
        if (Test-Path $root) { Get-ChildItem $root -Recurse -Filter $name -ErrorAction SilentlyContinue | Where-Object { $_.DirectoryName -like "*\x64" } }
    }
    $tool = $found | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $tool) { throw "$name not found. Install the Windows SDK or the NuGet package Microsoft.Windows.SDK.BuildTools." }
    $tool.FullName
}
$makeappx = Find-Tool "makeappx.exe"
$makepri = Find-Tool "makepri.exe"

$out = Join-Path $store "out"
$layout = Join-Path $out "layout-$Arch"
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
New-Item -ItemType Directory -Force $layout | Out-Null

# 1. The app, self-contained (no .NET to install), as plain files: MSIX compresses them itself.
dotnet publish $project -c Release -r "win-$Arch" --self-contained true -p:Store=true -p:DebugType=none -o $layout -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# 2. The images and the manifest, with the identity and the version filled in.
Copy-Item (Join-Path $store "Assets") (Join-Path $layout "Assets") -Recurse
$manifest = (Get-Content (Join-Path $store "AppxManifest.xml") -Raw -Encoding UTF8).
    Replace('$Name$', $id.Name).
    Replace('$Publisher$', [Security.SecurityElement]::Escape($id.Publisher)).
    Replace('$PublisherDisplayName$', [Security.SecurityElement]::Escape($id.PublisherDisplayName)).
    Replace('$Version$', $packageVersion).
    Replace('$Arch$', $Arch)
[IO.File]::WriteAllText((Join-Path $layout "AppxManifest.xml"), $manifest, (New-Object Text.UTF8Encoding $false))

# 3. resources.pri: lets Windows pick the right image size for each screen (scale-200, targetsize-24…).
$priConfig = Join-Path $out "priconfig.xml"
& $makepri createconfig /cf $priConfig /dq en-US /pv 10.0.0 /o | Out-Null
& $makepri new /pr $layout /cf $priConfig /mn (Join-Path $layout "AppxManifest.xml") /of (Join-Path $layout "resources.pri") /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri failed." }

# 4. The package.
$msix = Join-Path $out ("CleanDock_${version}_$Arch" + $(if ($Sign) { "-test" } else { "" }) + ".msix") # The test copy has its own name: the one to upload stays unsigned.
& $makeappx pack /d $layout /p $msix /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makeappx failed." }

# 5. Only to try it on this PC: sign it with a test certificate whose name matches the publisher.
if ($Sign) {
    $signtool = Find-Tool "signtool.exe"
    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $id.Publisher -and $_.NotAfter -gt (Get-Date) } | Select-Object -First 1
    if (-not $cert) {
        $cert = New-SelfSignedCertificate -Type Custom -Subject $id.Publisher -KeyUsage DigitalSignature -FriendlyName "CleanDock test signing" `
            -CertStoreLocation Cert:\CurrentUser\My -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
    }
    & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint $msix | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "signtool failed." }
    $cer = Join-Path $out "CleanDock-test.cer"
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null
    Write-Host "Signed for testing. To install it here, trust $cer once (as administrator):"
    Write-Host "  Import-Certificate -FilePath `"$cer`" -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
    Write-Host "then: Add-AppxPackage `"$msix`""
}

$size = [math]::Round((Get-Item $msix).Length / 1MB, 1)
Write-Host "Package: $msix ($size MB, version $packageVersion)"
