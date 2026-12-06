<#
.SYNOPSIS
    SrdHype masaüstü uygulamasını (ve isteğe bağlı olarak native Rust APO DLL'ini) kaynak koddan derler.
.EXAMPLE
    .\build.ps1
    .\build.ps1 -BuildNative
#>
param(
    [switch]$BuildNative
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $Root

$FrameworkDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$Csc = Join-Path $FrameworkDir "csc.exe"
$WpfDir = Join-Path $FrameworkDir "WPF"

if (-not (Test-Path $Csc)) {
    throw ".NET Framework 4.x csc.exe bulunamadı: $Csc"
}

Write-Host "[1/2] SrdHype.exe derleniyor..." -ForegroundColor Cyan

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/out:SrdHype.exe",
    "/win32icon:assets\icon.ico",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:$WpfDir\PresentationCore.dll",
    "/r:$WpfDir\PresentationFramework.dll",
    "/r:$WpfDir\WindowsBase.dll",
    "/r:System.Xaml.dll",
    "SrdHype.cs"
)

& $Csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "SrdHype.exe derlemesi başarısız oldu (çıkış kodu: $LASTEXITCODE)."
}

Write-Host "  -> SrdHype.exe başarıyla oluşturuldu." -ForegroundColor Green

if ($BuildNative) {
    Write-Host "[2/2] native\SrdHype.Apo.dll derleniyor (Rust no_std)..." -ForegroundColor Cyan
    $rustc = Get-Command rustc -ErrorAction SilentlyContinue
    if (-not $rustc) {
        throw "rustc bulunamadı. Rust kurulu değil veya PATH içinde değil."
    }

    & rustc `
        --crate-type cdylib `
        -C opt-level=3 `
        -C panic=abort `
        -C link-arg=/NODEFAULTLIB `
        -C link-arg=/ENTRY:DllMain `
        -o "native\SrdHype.Apo.dll" `
        "native\srdhype_apo.rs"

    if ($LASTEXITCODE -ne 0) {
        throw "Native APO DLL derlemesi başarısız oldu (çıkış kodu: $LASTEXITCODE). MSVC link.exe / Windows SDK (Developer PowerShell) gerektirebilir."
    }
    Write-Host "  -> native\SrdHype.Apo.dll başarıyla oluşturuldu." -ForegroundColor Green
}
else {
    Write-Host "[2/2] Native Rust DLL derlemesi atlandı (derlemek için -BuildNative parametresini kullanın)." -ForegroundColor DarkGray
}
