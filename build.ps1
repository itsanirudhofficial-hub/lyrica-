$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$BinDir = Join-Path $Root "bin"
if (!(Test-Path $BinDir)) {
    New-Item -ItemType Directory -Path $BinDir | Out-Null
}

$Wv2ManagedDir = Join-Path $Root "lib\webview2\lib\net462"
$Wv2NativeDll = Join-Path $Root "lib\webview2\runtimes\win-x64\native\WebView2Loader.dll"

if (!(Test-Path (Join-Path $Wv2ManagedDir "Microsoft.Web.WebView2.Wpf.dll"))) {
    throw "Missing WebView2 managed DLLs in $Wv2ManagedDir"
}

Copy-Item (Join-Path $Wv2ManagedDir "Microsoft.Web.WebView2.Core.dll") $BinDir -Force
Copy-Item (Join-Path $Wv2ManagedDir "Microsoft.Web.WebView2.Wpf.dll") $BinDir -Force
Copy-Item $Wv2NativeDll $BinDir -Force

$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$FxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$WpfDir = Join-Path $FxDir "WPF"
$WinMdDir = "C:\Windows\System32\WinMetadata"

$OutExe = Join-Path $BinDir "YtmLyrics.exe"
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
    "$BinDir\Microsoft.Web.WebView2.Core.dll",
    "$BinDir\Microsoft.Web.WebView2.Wpf.dll"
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

Write-Host "Compiling YtmLyrics.exe..."
& $Csc @ArgsList
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $OutExe"
