# CLAUDE.md — BuyableTugboats

Guía para trabajar en este repo. Leer antes de tocar código.

---

## Qué es

Plugin de **Rust** (Carbon **y** Oxide) que permite comprar un **Tugboat** en las aldeas de
pescadores, con propiedad por jugador/equipo, **armario de mantenimiento nativo** y decay
configurable. Pensado para servidores **PvE**.

Un solo archivo: `BuyableTugboats.cs` (~135 KB, ~2900 líneas). Sin dependencias externas.

---

## Reglas del proyecto

1. **Probar en Carbon Y en Oxide.** Ya hubo tres bugs que solo aparecían en Oxide.
2. **No inventar APIs.** Verificar contra `Assembly-CSharp.dll` con `ilspycmd`.
3. **Lo que se rompe se rehace**, no se parchea.
4. **Verificar antes de decir que anda.** Evidencia (log, RCON, screenshot), no suposiciones.
5. **Nada hardcodeado.** Ni rutas, ni IPs, ni credenciales, ni nombres de servidor.
   Todo por parámetro, variable de entorno o config del plugin.
6. El plugin **no depende del texto del NPC**: se engancha al prefab `boat_shopkeeper`.

---

## Entorno

Este repo contiene **solo el plugin**. Los servidores de prueba viven afuera.

### Estructura esperada

```
<algo>\Plugin Dev\                 ← este repo
    build.ps1
    BuyableTugboats.cs
    BuyableTugboats.csproj
    README.md
    CLAUDE.md
<algo>\Carbon Server (live)\server\   ← servidor Carbon con carbon\plugins
<algo>\Oxide Server (test)\server\    ← servidor Oxide con oxide\plugins
```

Las rutas de los servidores **no están en el código**: `build.ps1` las resuelve relativas al
script (un nivel arriba) o las toma de:

| Variable de entorno | Uso |
|---|---|
| `CARBON_STAGING_SERVER` | ruta al `server` de Carbon staging |
| `CARBON_LIVE_SERVER` | ruta al `server` de Carbon live |

### Compilar y desplegar

```powershell
# definir una vez (o pasar -LiveServer / -StagingServer en cada llamada)
$env:CARBON_LIVE_SERVER = "<ruta al server Carbon>"

.\build.ps1 -Plugin BuyableTugboats -Target live

# o indicando el server a mano
.\build.ps1 -Plugin BuyableTugboats -LiveServer "<ruta al server>"
```

El script compila con `dotnet` (control de errores) y copia el `.cs` a `carbon\plugins`.
Carbon lo recompila en caliente.

Para **Oxide** el deploy es manual: copiar el `.cs` a `oxide\plugins` y recargar.

### Recargar y ver logs

```powershell
# Carbon
c.reload BuyableTugboats
# Oxide
oxide.reload BuyableTugboats
```

Un comando RCON sin salida **no responde** (timeout = se ejecutó bien).

---

## Arquitectura del `.cs`

Dividido en `#region`:

| Región | Contenido |
|---|---|
| Constantes | prefabs, permisos, nombres de UI |
| Configuración | `Configuracion`, `MantenimientoCfg`, `Material` |
| Data | `Barco` (dueño, equipo, caja, `UltimoPago`), `Data` (persistencia) |
| Ciclo de vida | `Init`, `OnServerInitialized`, `Unload`, permisos |
| Mensajes | `T()` (traducción), `LoadDefaultMessages` |
| Hablar con el vendedor | `OnNpcConversationStart/Respond/Ended`, compra |
| UI | panel de compra, panel `/barco`, HUD |
| Caja de mantenimiento | `AsegurarCaja`, `PrepararCaja`, filtro, `AbrirCaja` |
| Mantenimiento | `IniciarMantenimiento`, `MantenimientoTick`, reparación/daño |
| Comandos admin | `bt.*` (diagnóstico y configuración) |

---

## APIs internas del juego (lo crítico)

Todo verificado decompilando `Assembly-CSharp.dll`. **Si el juego cambia, esto se rompe
primero** — correr `bt.check` después de cada update de Rust.

### El armario es un Tool Cupboard nativo colgado del barco

`MotorRowboat` (clase base de `Tugboat`) ya trae el mecanismo:

```csharp
public EntityRef<StorageContainer> storageUnitInstance;   // vínculo
// Save:  info.msg.motorBoat.storageid = storageUnitInstance.uid;
// Load:  storageUnitInstance.uid = info.msg.motorBoat.storageid;
```

Se crea el TC, `SetParent(tug)` + `enableSaving = true`, y se vincula con
`tug.storageUnitInstance.Set(caja)`. El juego lo guarda y restaura solo.

**NO tocar `storageUnitPrefab`**: si queda inválido, `CheckInvalidBoat()` hunde el barco.

### El TC se autodestruye si otro TC domina el building

```csharp
// BuildingPrivlidge.EnsurePrimary(), llamado desde DecayTick
if (dominatingBuildingPrivilege != null && dominatingBuildingPrivilege != this)
    Kill(DestroyMode.Gib);
```

Al pasar cerca de una base, el TC del barco entra en ese building y se suicida.

**Tres defensas (todas necesarias):**
1. `DecayEntity.decay = null` por reflexión (es `private`) → `DecayTick` retorna antes.
2. `OnEntityKill` devuelve `false` para la caja de un barco vivo (el hook es cancelable).
3. `DestroyImmediate` sobre `GroundWatch` y `DestroyOnGroundMissing`.
   **Ojo**: `Object.Destroy` es diferido y **no se aplica** en este server.

### Combustible y consumo

- `MotorRowboat.fuelPerSec` es `public float` → se asigna directo.
- El tanque es un `StorageContainer` hijo (`fuel_storage`). Para cambiar el combustible:
  `tanque.allowedItems = new[] { def }` + `tanque.inventory.SetOnlyAllowedItems(...)`.
- **Solo 3 válidos**: `lowgradefuel`, `crude.oil`, `diesel_barrel`.

### Filtro de depósito

`StorageContainer.CreateInventory` hace `_inventory.canAcceptItem = ItemFilter`.
Carbon **no** implementa `OnItemFilter`; el filtro va por el delegado, guardando el original.

### CUI

`CommunityEntity.AddUI` (cliente) hace `foreach (var c in json.GetArray("components"))`.
Si un elemento viaja **sin** la clave `components`, el cliente tira
*"RPC Error in AddUI: Object reference not set"*. **Nunca mandar elementos vacíos.**

Patrón correcto de botón: botón y texto en elementos **separados**, texto colgado del botón.

---

## Diferencias Carbon vs Oxide

| Tema | Carbon | Oxide |
|---|---|---|
| Permisos | suelen estar dados | arranca limpio → el plugin los otorga al grupo `default` |
| Idioma | resuelve distinto | **no degrada `es-ES` a `es`**: registrar cada locale |
| `OnItemFilter` | no existe | existe (no se usa) |
| Compilar | `Carbon.targets` | `Oxide.Core/Oxide.Rust/Oxide.References` + DLLs del juego **sin** `Newtonsoft.Json` |

**Idiomas registrados**: `es, es-ES, es-AR, es-MX, es-CL, es-CO, es-PE, es-VE, es-UY` y
`en, en-US, en-GB, en-AU`. El español va primero (es el default).

---

## Firma del hook de conversación

```csharp
void OnNpcConversationRespond(NPCTalking npc, BasePlayer player, ConversationData data,
                              ConversationData.AbstractSpeechNodeData speechNode, int responseIndex)
```

Usar `ConversationData.ResponseNode` **no matchea** y el hook nunca se dispara.
El patcher apunta a `NPCTalking.HandleResponse(BasePlayer, int, int, uint, uint, NetworkableId)`.

**Flujo**: `OnNpcConversationStart` no muestra nada → `OnNpcConversationRespond` abre el panel →
`OnNpcConversationEnded` lo destruye.

---

## Comandos (consola/RCON)

| Comando | Qué hace |
|---|---|
| `bt.check` | **Autodiagnóstico de 16 APIs.** Correr después de actualizar Rust. |
| `bt.barcos` | Estado de todos los barcos. |
| `bt.caja_test [netid]` | Verifica el armario: vínculo, slots, vida, filtros. |
| `bt.tc_diag` | Compara armarios: building, upkeep, protegido. |
| `bt.caja_pos [x y z]` | Mueve el armario (guarda en config). |
| `bt.caja_add <netid> <item> <cant>` | Carga material al armario. |
| `bt.recuperar [netid]` | Devuelve al armario lo dropeado cerca del barco. |
| `bt.drops` | Lista contenedores dropeados. |
| `bt.danio <netid> <hp>` | Baja la vida (para probar reparación). |
| `bt.fuels` | Lista los combustibles reales. |
| `bt.idioma` | Diagnóstico de idioma. |
| `bt.spawnpoints` / `bt.addspawnpoint` | Puntos de aparición por aldea. |

---

## Configuración

Se genera sola en `carbon/configs/BuyableTugboats.json` (o `oxide/config/`).

Bloques: **compra** (materiales, límites, reserva), **combustible** (tipo, consumo),
**mantenimiento** (intervalo de cobro, materiales, reparación, decay, capacidad, posición),
**mensajes** (idioma, permiso automático), **UI** (título, posición del menú).

### Semántica del mantenimiento

- Cada `Intervalo en segundos` (24 h) se **cobran** los materiales del armario.
- Con materiales: se repara en `MinutosReparacionCompleta` (30 → 100 HP/min).
- Sin materiales: se destruye en `HorasParaDestruirseSinMateriales` (48 h desde vida llena).
- **El armario nunca decae**: 100 HP contra 3000 del barco. Se repone cada 60 s y se recrea
  si falta. Si decayera, el barco quedaría irrecuperable.

---

## Estado actual

Validado en **Carbon** y **Oxide** (`bt.check` 16/16).

Funciona: compra, propiedad, armario persistente con candado, mantenimiento, reparación,
decay, combustible, idioma, permisos, HUD.

### Pendiente

- Probar el ciclo completo de compra **en Oxide** de punta a punta (el `CONSTRUIR`).
- Los puntos de spawn están en coordenadas de un mapa 3500; en otro mapa hay que redefinirlos
  con `bt.addspawnpoint`.
- Sin tests automatizados: la verificación es por RCON y en vivo.

---

## Antes de commitear

```powershell
# compilar (debe dar 0 Errores)
.\build.ps1 -Plugin BuyableTugboats -Target live

# verificar que carga
c.plugins     # Carbon
oxide.plugins # Oxide
```

El repo es **público**: no commitear configs con credenciales, logs, ni `bin/`/`obj/`
(ya están en `.gitignore`).
