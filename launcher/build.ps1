# Fabrique Praxis.exe avec le compilateur C# livré avec Windows (.NET Framework 4).
# Le moteur d'affichage WebView2 (paquet NuGet de Microsoft) est téléchargé puis rangé dans l'exe.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$ver = '1.0.2792.45'
$pkg = Join-Path $PSScriptRoot 'pkg'
if (-not (Test-Path "$pkg\ok")) {
  New-Item -ItemType Directory -Force $pkg | Out-Null
  Invoke-WebRequest -UseBasicParsing "https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/$ver" -OutFile "$pkg\wv2.zip"
  Expand-Archive -Force "$pkg\wv2.zip" "$pkg\wv2"
  New-Item -ItemType File "$pkg\ok" | Out-Null
}
$core = Get-ChildItem -Recurse "$pkg\wv2\lib" -Filter Microsoft.Web.WebView2.Core.dll | Where-Object { $_.FullName -match 'net4' } | Select-Object -First 1
$forms = Get-ChildItem -Recurse "$pkg\wv2\lib" -Filter Microsoft.Web.WebView2.WinForms.dll | Where-Object { $_.FullName -match 'net4' } | Select-Object -First 1
$loader = Get-ChildItem -Recurse "$pkg\wv2" -Filter WebView2Loader.dll | Where-Object { $_.FullName -match 'x64' } | Select-Object -First 1
if (-not $core -or -not $forms -or -not $loader) { throw 'paquet WebView2 incomplet' }
Write-Host "WebView2 : $($core.FullName)"
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Force bin | Out-Null
$icon = @(); if (Test-Path icon.ico) { $icon = @('/win32icon:icon.ico') }
& "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ @icon /out:"bin\Praxis.exe" `
  /r:"$fw\System.IO.Compression.dll" /r:"$fw\System.IO.Compression.FileSystem.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll `
  /r:"$($core.FullName)" /r:"$($forms.FullName)" `
  /resource:"$($core.FullName),Microsoft.Web.WebView2.Core.dll" /resource:"$($forms.FullName),Microsoft.Web.WebView2.WinForms.dll" /resource:"$($loader.FullName),WebView2Loader.dll" `
  Praxis.cs Window.cs Api.cs
if ($LASTEXITCODE -ne 0) { throw 'compilation refusée' }
Write-Host "Praxis.exe : $((Get-Item bin\Praxis.exe).Length) octets"
