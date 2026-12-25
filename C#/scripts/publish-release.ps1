<#
.SYNOPSIS
    Publica a versão oficial de produção (Release, self-contained win-x64) do Anotações Inteligente em C#,
    incluindo pasta Windows completa, pacote ZIP e instalador executável único (Setup.exe).
.DESCRIPTION
    1. Lê a versão oficial em VERSION.
    2. Executa a suíte completa de testes automatizados (Release) — opcionalmente ignorável com -SkipTests.
    3. Publica o executável self-contained win-x64 e todas as DLLs/recursos em C#\publish\Windows\.
    4. Gera o pacote ZIP completo de distribuição em C#\publish\AnotacoesInteligente-v<VERSION>-win-x64.zip.
    5. Gera o instalador executável único (Compatível com o atualizador automático do Python e do C#) em
       C#\publish\AnotacoesInteligente_Setup_v<VERSION>.exe.
    6. Nunca altera nem sobrescreve a pasta de dados do usuário (%LOCALAPPDATA%\DiarioAnotacoes\).
#>
param(
    [switch]$SkipTests,
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"

$RootDir = Split-Path -Parent $PSScriptRoot
$VersionFile = Join-Path $RootDir "VERSION"
$SlnFile = Join-Path $RootDir "DailyNotes.sln"
$DesktopProj = Join-Path $RootDir "src\DailyNotes.Desktop\DailyNotes.Desktop.csproj"
$InstallerProj = Join-Path $RootDir "src\DailyNotes.Installer\DailyNotes.Installer.csproj"

if (-not (Test-Path $VersionFile)) {
    throw "Arquivo VERSION não encontrado em $VersionFile"
}

$Version = (Get-Content $VersionFile -Raw).Trim().TrimStart('v', 'V')
$PublishRoot = Join-Path $RootDir "publish"
$OutDir = Join-Path $PublishRoot "Windows"
$ZipPath = Join-Path $PublishRoot "AnotacoesInteligente-v$Version-$Runtime.zip"
$InstallerTmpDir = Join-Path $PublishRoot "_installer_stage"
$SetupExeDest = Join-Path $PublishRoot "AnotacoesInteligente_Setup_v$Version.exe"

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "  Anotações Inteligente — Publicação Oficial v$Version" -ForegroundColor Cyan
Write-Host "  Destino    : $OutDir" -ForegroundColor Cyan
Write-Host "  Pacote ZIP : $ZipPath" -ForegroundColor Cyan
Write-Host "  Instalador : $SetupExeDest" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host "`n[1/5] Executando suíte de testes automatizados (Release)..." -ForegroundColor Yellow
    dotnet test $SlnFile -c Release --nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw "A suíte de testes falhou. Publicação abortada."
    }
}

Write-Host "`n[2/5] Limpando pasta de publicação anterior..." -ForegroundColor Yellow
if (Test-Path $OutDir) { Remove-Item -Path $OutDir -Recurse -Force }
if (Test-Path $ZipPath) { Remove-Item -Path $ZipPath -Force }
if (Test-Path $InstallerTmpDir) { Remove-Item -Path $InstallerTmpDir -Recurse -Force }
if (Test-Path $SetupExeDest) { Remove-Item -Path $SetupExeDest -Force }
New-Item -ItemType Directory -Path $PublishRoot -Force | Out-Null

Write-Host "`n[3/5] Publicando executável self-contained ($Runtime)..." -ForegroundColor Yellow
dotnet publish $DesktopProj `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:PublishReadyToRun=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $OutDir `
    --nologo

if ($LASTEXITCODE -ne 0) {
    throw "Falha ao publicar $DesktopProj"
}

$ExePath = Join-Path $OutDir "AnotacoesInteligente.exe"
if (-not (Test-Path $ExePath)) {
    throw "Executável não encontrado após publicação: $ExePath"
}

Write-Host "`n[4/5] Gerando pacote ZIP completo de distribuição..." -ForegroundColor Yellow
Compress-Archive -Path (Join-Path $OutDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal -Force

Write-Host "`n[5/5] Gerando instalador único (AnotacoesInteligente_Setup_v$Version.exe)..." -ForegroundColor Yellow
dotnet publish $InstallerProj `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:AppPayloadZipPath="$ZipPath" `
    -o $InstallerTmpDir `
    --nologo

if ($LASTEXITCODE -ne 0) {
    throw "Falha ao publicar $InstallerProj"
}

$BuiltSetup = Join-Path $InstallerTmpDir "AnotacoesInteligente_Setup.exe"
if (-not (Test-Path $BuiltSetup)) {
    throw "Instalador não encontrado após publicação: $BuiltSetup"
}

Move-Item -Path $BuiltSetup -Destination $SetupExeDest -Force
Remove-Item -Path $InstallerTmpDir -Recurse -Force

$Files = Get-ChildItem -Path $OutDir -Recurse -File
$TotalMb = [Math]::Round((($Files | Measure-Object -Property Length -Sum).Sum / 1MB), 2)
$ZipMb = [Math]::Round(((Get-Item $ZipPath).Length / 1MB), 2)
$SetupMb = [Math]::Round(((Get-Item $SetupExeDest).Length / 1MB), 2)

Write-Host "`nPublicação concluída com sucesso!" -ForegroundColor Green
Write-Host "  Versão     : $Version"
Write-Host "  Executável : $ExePath"
Write-Host "  Arquivos   : $($Files.Count) ($TotalMb MB)"
Write-Host "  Pacote ZIP : $ZipPath ($ZipMb MB)"
Write-Host "  Instalador : $SetupExeDest ($SetupMb MB)"
Write-Host "  Dados Prod : $env:LOCALAPPDATA\DiarioAnotacoes\ (independente do executável)"
