# Собирает архив релиза: dist\donedock-<версия>-win-x64.zip и копию dist\donedock-win-x64.zip.
# Виджет — один exe со средой .NET внутри: пользователю ничего ставить не нужно.
$ErrorActionPreference = 'Stop'

$proj    = Join-Path $PSScriptRoot 'widget\DoneDock.csproj'
$version = ([xml](Get-Content $proj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$name    = "donedock-$version-win-x64"
$dist    = Join-Path $PSScriptRoot 'dist'
$stage   = Join-Path $dist $name
$zip     = Join-Path $dist "$name.zip"

if (Test-Path $stage) { [IO.Directory]::Delete($stage, $true) }
if (Test-Path $zip)   { [IO.File]::Delete($zip) }

dotnet publish $proj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
  -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw 'Сборка не удалась' }

Copy-Item (Join-Path $PSScriptRoot 'docs\release-readme.txt') (Join-Path $stage 'README.txt')
Copy-Item (Join-Path $PSScriptRoot 'LICENSE') (Join-Path $stage 'LICENSE.txt')

Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
$size = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "Релиз: $zip ($size МБ)"

# Копия без версии в имени — её тоже прикладываем к каждому релизу, чтобы
# https://github.com/KotovDima1C/donedock/releases/latest/download/donedock-win-x64.zip
# (кнопка «Скачать» на сайте) всегда вела на свежую сборку.
$latest = Join-Path $dist 'donedock-win-x64.zip'
Copy-Item $zip $latest -Force
Write-Host "Приложить также: $latest"
Write-Host "  gh release create v$version `"$zip`" `"$latest`" --repo KotovDima1C/donedock ..."
