$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$BinDir = Join-Path $Root "bin"
$DistDir = Join-Path $Root "dist"
if (!(Test-Path $BinDir)) {
    New-Item -ItemType Directory -Path $BinDir | Out-Null
}
if (!(Test-Path $DistDir)) {
    New-Item -ItemType Directory -Path $DistDir | Out-Null
}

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

# Clean up legacy executable name if present
$OldExe = Join-Path $BinDir "YtmLyrics.exe"
if (Test-Path $OldExe) {
    Remove-Item $OldExe -Force -ErrorAction SilentlyContinue
}

$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$FxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$WpfDir = Join-Path $FxDir "WPF"
$WinMdDir = "C:\Windows\System32\WinMetadata"

$OutExe = Join-Path $BinDir "Lyrica.exe"
$DistExe = Join-Path $DistDir "Lyrica.exe"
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

# Embed WebView2 runtime DLLs + assets + web UI into Lyrica.exe for standalone single-EXE distribution
$EmbedFiles = @(
    @{ Path = $CoreDll; Name = "res:bin/Microsoft.Web.WebView2.Core.dll" },
    @{ Path = $WpfDll; Name = "res:bin/Microsoft.Web.WebView2.Wpf.dll" },
    @{ Path = $LoaderDll; Name = "res:bin/WebView2Loader.dll" }
)

$AssetsDir = Join-Path $Root "assets"
if (Test-Path $AssetsDir) {
    Get-ChildItem -Path $AssetsDir -File | ForEach-Object {
        $EmbedFiles += @{ Path = $_.FullName; Name = ("res:assets/" + $_.Name) }
    }
}

$WebDir = Join-Path $Root "web"
if (Test-Path $WebDir) {
    $WebPrefixLen = $WebDir.TrimEnd('\').Length + 1
    Get-ChildItem -Path $WebDir -File -Recurse | ForEach-Object {
        $rel = $_.FullName.Substring($WebPrefixLen).Replace('\', '/')
        $EmbedFiles += @{ Path = $_.FullName; Name = ("res:web/" + $rel) }
    }
}

foreach ($e in $EmbedFiles) {
    $ArgsList += "/resource:`"$($e.Path)`",$($e.Name)"
}

foreach ($s in $SourceFiles) {
    $ArgsList += "`"$s`""
}

Write-Host "Compiling standalone Lyrica.exe..."
& $Csc @ArgsList
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe failed with exit code $LASTEXITCODE"
}

Copy-Item $OutExe $DistExe -Force
Write-Host "Build succeeded: $OutExe"
Write-Host "Standalone EXE ready: $DistExe"
