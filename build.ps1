param(
    [ValidateSet('staging', 'live', 'both')]
    [string]$Target = 'live',

    [string]$Plugin = 'BuyableTugboats',

    # Rutas de los servers Carbon. Si no se pasan, se toman de variables de entorno.
    [string]$StagingServer = $env:CARBON_STAGING_SERVER,
    [string]$LiveServer    = $env:CARBON_LIVE_SERVER
)

$ErrorActionPreference = 'Stop'

# Raiz del repo (donde viven el .cs y el .csproj)
$raiz = $PSScriptRoot
if (-not $raiz) { $raiz = (Get-Location).Path }

$cs   = Join-Path $raiz "$Plugin.cs"
$proj = Join-Path $raiz "$Plugin.csproj"

if (-not (Test-Path $cs))   { throw "no encuentro el fuente: $cs" }
if (-not (Test-Path $proj)) { throw "no encuentro el proyecto: $proj" }

$instances = @{}
if ($StagingServer) { $instances['staging'] = $StagingServer }
if ($LiveServer)    { $instances['live']    = $LiveServer }

if ($instances.Count -eq 0) {
    throw @"
No hay server configurado.

  Definí la variable de entorno CARBON_LIVE_SERVER apuntando a la carpeta 'server'
  del server Carbon (la que contiene Carbon.targets y carbon\plugins), o pasala:

    .\build.ps1 -LiveServer "<ruta al server>"
"@
}

$destinos = if ($Target -eq 'both') { @('staging', 'live') } else { @($Target) }

foreach ($nombre in $destinos) {
    $server = $instances[$nombre]
    if (-not $server) {
        Write-Warning "[$nombre] no configurado - se saltea"
        continue
    }
    if (-not (Test-Path (Join-Path $server 'Carbon.targets'))) {
        Write-Warning "[$nombre] falta Carbon.targets en $server - se saltea"
        continue
    }

    Write-Host "== compilando $Plugin para $nombre ==" -ForegroundColor Cyan
    & dotnet build $proj -c Debug "-p:CarbonRoot=$server" -v minimal
    if ($LASTEXITCODE -ne 0) { throw "fallo la compilacion para $nombre" }

    $dll = Join-Path $raiz "bin\Debug\$Plugin.dll"
    if (-not (Test-Path $dll)) { throw "no se genero $dll" }

    $plugins = Join-Path $server 'carbon\plugins'
    New-Item -ItemType Directory -Force -Path $plugins | Out-Null

    # Carbon compila los .cs en caliente y NO carga los .dll: el build con dotnet es
    # solo control de errores, lo que se despliega es el fuente.
    Copy-Item $cs $plugins -Force
    Remove-Item (Join-Path $plugins "$Plugin.dll") -Force -ErrorAction SilentlyContinue

    $kb = [math]::Round((Get-Item $dll).Length / 1KB, 1)
    Write-Host "[$nombre] $Plugin.cs -> $plugins (compilado OK, $kb KB el dll de control)" -ForegroundColor Green
}

Write-Host ""
Write-Host "Carbon recarga en caliente: si el server esta corriendo, el plugin se aplica solo." -ForegroundColor DarkGray
