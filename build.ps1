param(
    [ValidateSet('oxide', 'carbon', 'both')]
    [string]$Engine = 'oxide',

    [string]$Plugin = 'BuyableTugboats',

    # Carpeta 'server' del server Oxide (la que contiene oxide\plugins y
    # RustDedicated_Data\Managed). Se puede pasar o definir por variable de entorno.
    [string]$OxideServer = $env:OXIDE_SERVER,

    # Carpeta 'server' del server Carbon (la que contiene Carbon.targets y carbon\plugins).
    [string]$CarbonServer = $env:CARBON_LIVE_SERVER,

    # Solo compilar, sin copiar al server
    [switch]$CompileOnly
)

$ErrorActionPreference = 'Stop'

$raiz = $PSScriptRoot
if (-not $raiz) { $raiz = (Get-Location).Path }

$cs   = Join-Path $raiz "$Plugin.cs"
$proj = Join-Path $raiz "$Plugin.csproj"

if (-not (Test-Path $cs)) { throw "no encuentro el fuente: $cs" }

# ---------------------------------------------------------------------------
# OXIDE
# ---------------------------------------------------------------------------
function Build-Oxide([string]$server) {
    if (-not $server) { throw "Oxide: falta la ruta del server (-OxideServer o `$env:OXIDE_SERVER)" }

    $man = Join-Path $server 'RustDedicated_Data\Managed'
    if (-not (Test-Path $man)) { throw "Oxide: no encuentro $man" }

    # Todas las DLLs del juego + Oxide, menos Carbon y Newtonsoft (viene en Oxide.References)
    $dlls = Get-ChildItem $man -Filter '*.dll' |
            Where-Object { $_.Name -notmatch '^(Carbon|Newtonsoft\.Json)' }

    if (-not ($dlls | Where-Object { $_.Name -eq 'Oxide.Core.dll' })) {
        throw "Oxide: no encuentro Oxide.Core.dll en $man (¿el server tiene Oxide instalado?)"
    }

    $refs = ($dlls | ForEach-Object {
        '    <Reference Include="' + [System.IO.Path]::GetFileNameWithoutExtension($_.Name) + '">' +
        '<HintPath>' + $_.FullName + '</HintPath><Private>false</Private></Reference>'
    }) -join "`n"

    $tmpProj = Join-Path $raiz "obj\oxide-build\$Plugin.csproj"
    New-Item -ItemType Directory -Force -Path (Split-Path $tmpProj) | Out-Null

    $xml = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
    <LangVersion>latest</LangVersion>
    <AssemblyName>$Plugin</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AutoGenerateBindingRedirects>false</AutoGenerateBindingRedirects>
    <GenerateBindingRedirectsOutputType>false</GenerateBindingRedirectsOutputType>
    <NoWarn>MSB3277;MSB3245;CS0618;CS0108;CS0114;CS1701;CS1702</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$cs" />
$refs
  </ItemGroup>
</Project>
"@
    [System.IO.File]::WriteAllText($tmpProj, $xml, (New-Object System.Text.UTF8Encoding($false)))

    Write-Host "== compilando $Plugin contra Oxide ==" -ForegroundColor Cyan
    & dotnet build $tmpProj -c Release -v minimal --nologo
    if ($LASTEXITCODE -ne 0) { throw "Oxide: fallo la compilacion" }

    if ($CompileOnly) { Write-Host "Oxide: solo compilacion, no se copia" -ForegroundColor DarkGray; return }

    $plugins = Join-Path $server 'oxide\plugins'
    New-Item -ItemType Directory -Force -Path $plugins | Out-Null
    Copy-Item $cs $plugins -Force
    Write-Host "Oxide: $Plugin.cs -> $plugins" -ForegroundColor Green
    Write-Host "  recargar con:  oxide.reload $Plugin" -ForegroundColor DarkGray
}

# ---------------------------------------------------------------------------
# CARBON
# ---------------------------------------------------------------------------
function Build-Carbon([string]$server) {
    if (-not $server) { throw "Carbon: falta la ruta del server (-CarbonServer o `$env:CARBON_LIVE_SERVER)" }
    if (-not (Test-Path (Join-Path $server 'Carbon.targets'))) { throw "Carbon: falta Carbon.targets en $server" }
    if (-not (Test-Path $proj)) { throw "Carbon: no encuentro $proj" }

    Write-Host "== compilando $Plugin contra Carbon ==" -ForegroundColor Cyan
    & dotnet build $proj -c Debug "-p:CarbonRoot=$server" -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Carbon: fallo la compilacion" }

    if ($CompileOnly) { Write-Host "Carbon: solo compilacion, no se copia" -ForegroundColor DarkGray; return }

    $plugins = Join-Path $server 'carbon\plugins'
    New-Item -ItemType Directory -Force -Path $plugins | Out-Null
    Copy-Item $cs $plugins -Force
    Remove-Item (Join-Path $plugins "$Plugin.dll") -Force -ErrorAction SilentlyContinue
    Write-Host "Carbon: $Plugin.cs -> $plugins" -ForegroundColor Green
    Write-Host "  recargar con:  c.reload $Plugin" -ForegroundColor DarkGray
}

# ---------------------------------------------------------------------------

switch ($Engine) {
    'oxide'  { Build-Oxide  $OxideServer }
    'carbon' { Build-Carbon $CarbonServer }
    'both'   { Build-Oxide $OxideServer; Build-Carbon $CarbonServer }
}
