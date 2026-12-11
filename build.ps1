$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$BinDir = Join-Path $Root "bin"
$DistDir = Join-Path $Root "dist"
$PortableDir = Join-Path $DistDir "Lyrica-win-x64"
$ZipPath = Join-Path $DistDir "Lyrica-win-x64.zip"

if (!(Test-Path $BinDir)) { New-Item -ItemType Directory -Path $BinDir | Out-Null }
if (!(Test-Path $DistDir)) { New-Item -ItemType Directory -Path $DistDir | Out-Null }

$Wv2ManagedDir = Join-Path $Root "lib\webview2\lib\net462"
$Wv2NativeDll = Join-Path $Root "lib\webview2\runtimes\win-x64\native\WebView2Loader.dll"

if (!(Test-Path (Join-Path $Wv2ManagedDir "Microsoft.Web.WebView2.Wpf.dll"))) {
    throw "Missing WebView2 managed DLLs in $Wv2ManagedDir"
}

$CoreDll = Join-Path $BinDir "Microsoft.Web.WebView2.Core.dll"
$WpfDll = Join-Path $BinDir "Microsoft.Web.WebView2.Wpf.dll"
$LoaderDll = Join-Path $BinDir "WebView2Loader.dll"

Copy-Item (Join-Path $Wv2ManagedDir "Microsoft.Web.WebView2.Core.dll") $CoreDll -Force
Copy-Item (Join-Path $Wv2ManagedDir "Microsoft.Web.WebView2.Wpf.dll") $WpfDll -Force
Copy-Item $Wv2NativeDll $LoaderDll -Force

# Clean up legacy artifacts if present
$OldExe = Join-Path $BinDir "YtmLyrics.exe"
if (Test-Path $OldExe) { Remove-Item $OldExe -Force -ErrorAction SilentlyContinue }
$OldDistExe = Join-Path $DistDir "Lyrica.exe"
if (Test-Path $OldDistExe) { Remove-Item $OldDistExe -Force -ErrorAction SilentlyContinue }

$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$FxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$WpfDir = Join-Path $FxDir "WPF"
$WinMdDir = "C:\Windows\System32\WinMetadata"

$OutExe = Join-Path $BinDir "Lyrica.exe"
$Manifest = Join-Path $Root "app.manifest"
$AppIcon = Join-Path $Root "assets\app-icon.ico"

$SourceFiles = Get-ChildItem -Path (Join-Path $Root "src") -Filter "*.cs" -Recurse | ForEach-Object { $_.FullName }

$Refs = @(
    "$FxDir\System.dll",
    "$FxDir\System.Core.dll",
    "$FxDir\System.Drawing.dll",
    "$FxDir\System.Net.Http.dll",
    "$FxDir\System.Web.Extensions.dll",
    "$FxDir\System.Windows.Forms.dll",
    "$FxDir\System.Xaml.dll",
    "$FxDir\System.Runtime.dll",
    "$FxDir\System.Runtime.InteropServices.WindowsRuntime.dll",
    "$FxDir\System.Runtime.WindowsRuntime.dll",
    "$FxDir\System.Threading.Tasks.dll",
    "$WpfDir\PresentationCore.dll",
    "$WpfDir\PresentationFramework.dll",
    "$WpfDir\WindowsBase.dll",
    "$WinMdDir\Windows.Foundation.winmd",
    "$WinMdDir\Windows.Media.winmd",
    "$WinMdDir\Windows.Storage.winmd",
    $CoreDll,
    $WpfDll
)

$ArgsList = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/platform:x64",
    "/win32manifest:`"$Manifest`"",
    "/out:`"$OutExe`""
)

if (Test-Path $AppIcon) {
    $ArgsList += "/win32icon:`"$AppIcon`""
}

foreach ($r in $Refs) {
    $ArgsList += "/reference:`"$r`""
}

foreach ($s in $SourceFiles) {
    $ArgsList += "`"$s`""
}

Write-Host "Compiling clean Lyrica.exe..."
& $Csc @ArgsList
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe failed with exit code $LASTEXITCODE"
}

# Build clean portable folder & zip (keeps Microsoft-signed WebView2 DLLs external so no EXE packing/dropper heuristic triggers)
if (Test-Path $PortableDir) { Remove-Item $PortableDir -Recurse -Force }
New-Item -ItemType Directory -Path $PortableDir | Out-Null

Copy-Item $OutExe $PortableDir -Force
Copy-Item $CoreDll $PortableDir -Force
Copy-Item $WpfDll $PortableDir -Force
Copy-Item $LoaderDll $PortableDir -Force
Copy-Item (Join-Path $Root "web") (Join-Path $PortableDir "web") -Recurse -Force
Copy-Item (Join-Path $Root "assets") (Join-Path $PortableDir "assets") -Recurse -Force

if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
Compress-Archive -Path (Join-Path $PortableDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal

Write-Host "Build succeeded: $OutExe"
Write-Host "Portable folder ready: $PortableDir"
Write-Host "Portable zip ready: $ZipPath"
