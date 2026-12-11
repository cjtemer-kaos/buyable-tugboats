# BuyableTugboats

Plugin para **Carbon / Oxide (Rust)** que permite comprar un **Tugboat** (remolcador) en las
aldeas de pescadores (Fishing Village), con **propiedad por jugador o equipo**, **armario de
mantenimiento nativo** y **decay configurable**.

Pensado para servidores **PvE**: el barco pertenece a quien lo compró y nadie más lo usa.

---

## Índice

1. [Qué hace](#qué-hace)
2. [Instalación](#instalación)
3. [Permisos](#permisos)
4. [Cómo se compra](#cómo-se-compra)
5. [Configuración](#configuración)
6. [Comandos del jugador](#comandos-del-jugador)
7. [Comandos de administrador](#comandos-de-administrador)
8. [Cómo funciona el mantenimiento](#cómo-funciona-el-mantenimiento)
9. [Notas técnicas](#notas-técnicas)
10. [Problemas frecuentes](#problemas-frecuentes)

---

## Qué hace

- Compra del barco conversando con el **vendedor de barcos** (`boat_shopkeeper`), sin depender
  del texto del NPC: funciona con el cliente en cualquier idioma.
- El barco aparece en un **punto libre del muelle** (configurable por aldea).
- Queda **reservado para el comprador** durante un tiempo antes de que otros lo puedan tomar.
- **Propiedad real**: dueño por SteamID + equipo, protegido con el `VehiclePrivilege` del barco.
- **Armario de mantenimiento** (Tool Cupboard) colgado del barco, con panel de inventario,
  persistente entre reinicios y con candado posible.
- **Decay propio**: si el armario no tiene los materiales, el barco se va dañando; si los tiene,
  se repara solo.
- **Panel `/barco`** con motor, luces, caja y estado.
- **HUD** con combustible y tiempo de mantenimiento disponible.

---

## Instalación

1. Copiar `BuyableTugboats.cs` en:
   ```
   <servidor>/carbon/plugins/
   ```
   (o `oxide/plugins/` si usás Oxide)

2. Reiniciar el servidor o ejecutar:
   ```
   c.reload BuyableTugboats
   ```
   (Oxide: `oxide.reload BuyableTugboats`)

3. Al cargar se genera automáticamente:
   ```
   carbon/configs/BuyableTugboats.json
   ```

4. Ajustá la config a gusto y recargá el plugin.

> **Importante:** los puntos de aparición de los barcos vienen configurados para las dos aldeas
> de pescadores del mapa estándar. Si tu mapa es distinto, usá `bt.spawnpoints` y `bt.addspawnpoint`
> para revisarlos/redefinirlos.

---

## Permisos

| Permiso | Qué permite |
|---|---|
| `buyabletugboats.use` | Usar el plugin (comprar). |
| `buyabletugboats.vip` | Comprar **gratis**. |
| `buyabletugboats.admin` | Acceso a funciones de administración. |

**Carbon:**
```
c.grant <steamid> buyabletugboats.use
c.grant group vip buyabletugboats.vip
c.revoke <steamid> buyabletugboats.use
c.show <steamid>
```

**Oxide:**
```
oxide.grant user <steamid> buyabletugboats.use
oxide.revoke user <steamid> buyabletugboats.use
```

---

## Cómo se compra

1. Ir a una **Fishing Village**.
2. Hablar con el **vendedor de barcos**.
3. Se abre el **menú de compra integrado en el diálogo del NPC** (misma zona de la pantalla).
4. Pagar los materiales configurados con el botón **BUILD**.
5. El barco aparece en el muelle y queda reservado para vos.

> El menú se abre con solo hablarle al vendedor, sin importar el idioma del cliente: el plugin
> se engancha al NPC por su prefab (`boat_shopkeeper`), no por el texto de las respuestas.

---

## Configuración

Archivo: `carbon/configs/BuyableTugboats.json`

### Compra

| Opción | Descripción |
|---|---|
| `Materiales para comprar un Tugboat` | Lista de materiales. Cada uno: `Shortname`, `Skin`, `Cantidad`. |
| `Segundos que el barco queda reservado al comprador` | Tiempo durante el cual nadie más puede montarlo. |
| `Borrar el barco si no lo reclama a tiempo` | Si el comprador no lo reclama, se elimina. |
| `Combustible inicial (unidades)` | Cuánto combustible trae el barco al comprarse. |
| `Máximo de barcos por jugador por wipe [0 = sin límite]` | Límite por jugador. |
| `Máximo de Tugboats en el servidor [0 = sin límite]` | Límite global. |
| `Marcar la ubicación del barco en pantalla al comprar` | Muestra la posición en el mapa. |
| `Título de la ventana` | Texto del menú de compra. |

**Ejemplo de costo con dos materiales:**
```json
"Materiales para comprar un Tugboat": [
  { "Shortname": "scrap", "Skin": 0, "Cantidad": 3000 },
  { "Shortname": "metal.fragments", "Skin": 0, "Cantidad": 500 }
]
```

### Combustible

| Opción | Descripción |
|---|---|
| `Tipo de combustible del barco (shortname)` | Qué combustible acepta el tanque. |
| `Consumo de combustible por segundo [-1 = el del prefab]` | `-1` deja el valor original del juego. |

**Combustibles válidos** (los únicos tres del juego):

| Shortname | Nombre |
|---|---|
| `lowgradefuel` | Low Grade Fuel |
| `crude.oil` | Crude Oil |
| `diesel_barrel` | Diesel Fuel |

Si se escribe otro, el plugin avisa en consola y usa `lowgradefuel`.

> Al cambiar el tipo de combustible, **vaciá el tanque primero**: lo que ya estaba adentro
> se queda hasta que se consuma.

### Mantenimiento (bloque `Mantenimiento`)

| Opción | Descripción |
|---|---|
| `Activo` | Prende/apaga todo el sistema de mantenimiento. |
| `Intervalo en segundos` | Cada cuánto se **cobran** los materiales (86400 = 24 h). |
| `Daño por intervalo si NO tiene mantenimiento` | HP que pierde sin materiales (solo si el campo de horas está en `0`). |
| `Horas que tarda en destruirse el barco SIN materiales` | Tiempo exacto desde vida llena hasta hundirse. `48` = 2 días. **Recomendado.** |
| `Minutos que tarda en reparar el barco al 100% con materiales` | Velocidad de reparación. `30` = 100 HP/min en un barco de 3000. |
| `Reparación por intervalo si tiene mantenimiento` | Solo se usa si el campo anterior está en `0`. |
| `Materiales que consume por intervalo (de la caja del barco)` | Lista de materiales del mantenimiento. |
| `Permitir que otros jugadores dañen el barco (PvP)` | Si `false`, el barco es invulnerable para terceros. |
| `Capacidad de la caja virtual por material [0 = sin límite]` | Tope por material en el armario. |
| `Posicion de la caja en el barco - X / Y / Z` | Posición del armario (local al casco). |

**Ejemplo de mantenimiento diario:**
```json
"Mantenimiento": {
  "Activo": true,
  "Intervalo en segundos": 86400,
  "Daño por intervalo si NO tiene mantenimiento": 60.0,
  "Minutos que tarda en reparar el barco al 100% con materiales": 30.0,
  "Materiales que consume por intervalo (de la caja del barco)": [
    { "Shortname": "wood", "Skin": 0, "Cantidad": 3000 },
    { "Shortname": "metal.fragments", "Skin": 0, "Cantidad": 1000 }
  ],
  "Permitir que otros jugadores dañen el barco (PvP)": false,
  "Capacidad de la caja virtual por material [0 = sin límite]": 30000,
  "Posicion de la caja en el barco - X (local, ajustable con bt.caja_pos)": 0.0,
  "Posicion de la caja en el barco - Y (local)": 5.6,
  "Posicion de la caja en el barco - Z (local)": 0.5
}
```

### Mensajes

| Opción | Descripción |
|---|---|
| `Idioma de los mensajes (es / en)` | Idioma de los textos del plugin. |
| `Dar el permiso de uso al grupo default automaticamente` | Otorga `buyabletugboats.use` al grupo `default` al cargar. |

> El español es el idioma base del plugin. En Oxide el idioma por defecto es el primero
> registrado, por eso el español va primero: si no, el menú aparece en inglés aunque el
> servidor sea en español.

---

## Comandos del jugador

| Comando | Qué hace |
|---|---|
| `/barco` | Abre el **panel de gestión** del barco. |
| `/barco chat` | Muestra el estado por chat (respaldo si el panel falla). |
| `/caja` | Abre el **armario de mantenimiento**. |
| `/motor` | Enciende/apaga el motor. |
| `/luces` | Enciende/apaga las luces. |

### El panel `/barco`

| Botón | Acción |
|---|---|
| **ENGINE** | Enciende/apaga el motor. |
| **LIGHTS** | Enciende/apaga las luces. |
| **MAINTENANCE BOX** | Abre el armario. |
| **CLOSE** | Cierra el panel. |

> El motor solo arranca con el jugador **sentado al timón** (lo exige el propio Rust: sin
> conductor reciente, el motor se apaga solo).

### El armario

- Se abre desde `/caja`, desde el panel, o **apuntándolo y apretando E**.
- Solo acepta **los materiales del mantenimiento** configurados.
- Tiene **tope por material** (configurable).
- Se le puede poner **candado de código**.
- Persiste entre reinicios y mientras el barco navega.

---

## Comandos de administrador

Todos se ejecutan por **consola del servidor o RCON**. La mayoría son de diagnóstico.

### Puntos de aparición

| Comando | Qué hace |
|---|---|
| `bt.spawnpoints` | Lista los puntos configurados por aldea. |
| `bt.addspawnpoint <aldea> <x> <y> <z>` | Agrega un punto de aparición. |

### Inventario del armario

| Comando | Qué hace |
|---|---|
| `bt.caja_add <netid> <shortname> <cantidad>` | Agrega material al armario del barco. |

Ejemplo:
```
bt.caja_add 359772 wood 3000
bt.caja_add 359772 metal.fragments 1000
```

### Posición del armario

| Comando | Qué hace |
|---|---|
| `bt.caja_pos` | Muestra la posición actual del armario. |
| `bt.caja_pos <x> <y> <z>` | Mueve el armario y **guarda** la posición en la config. |

### Diagnóstico

| Comando | Qué hace |
|---|---|
| `bt.check` | **Autodiagnóstico**: verifica que existan todas las APIs internas del juego que usa el plugin. |
| `bt.barcos` | Estado de todos los barcos: vida, dueño, combustible, caja, materiales. |
| `bt.diag <steamid>` | Diagnóstico de un jugador. |
| `bt.caja_test [netid]` | Verifica el armario: vínculo, slots, posición, filtros. |
| `bt.tc_diag` | Compara todos los armarios: building, upkeep, protegido. |
| `bt.fuels` | Lista los combustibles reales del juego. |
| `bt.danio <netid> <hp>` | Baja la vida del barco (para probar la reparación). |

---

## Cómo funciona el mantenimiento

1. El armario del barco guarda los **materiales de mantenimiento**.
2. Cada `Intervalo en segundos` se **cobran** esos materiales.
3. Mientras haya los materiales completos, el barco **se repara solo** a la velocidad de
   `Minutos que tarda en reparar el barco al 100%`.
4. Si **no** hay materiales, el barco **pierde vida** a la velocidad de
   `Daño por intervalo si NO tiene mantenimiento`.
5. Cuando la vida llega a 0, el barco se destruye.

### Ejemplo con los valores por defecto

- Barco de 3000 HP.
- Armario con 3000 madera + 1000 metal.
- Cada 24 h se cobran esos materiales.
- Mientras los tenga, se repara a 100 HP/minuto (30 min de 0 a 3000).
- **Sin materiales, el barco se destruye en 48 h exactas** (2 días) desde vida llena.

### El armario nunca decae

El armario tiene solo 100 HP y el barco 3000: si ambos decayeran igual, el armario se rompería
30 veces más rápido y el barco quedaría irrecuperable (sin dónde poner materiales).

Por eso el armario es **inmune al decay**: cada 60 s el plugin lo repone a full, y si llegara a
faltar lo recrea y lo vuelve a vincular. El castigo (perder vida) va solo sobre el barco.

### El HUD

Abajo a la derecha aparece:

```
MANTENIMIENTO   3d 0h
```

Ese número es **cuánto alcanza el material** que hay en el armario, no el tiempo hasta el
próximo cobro. El limitante es siempre el material del que menos hay en proporción
(por ejemplo: 10464 madera ÷ 3000 = 3 días; 6894 metal ÷ 1000 = 6 días → muestra 3 días).

Color verde si tiene materiales, naranja con `SIN MATERIALES` si no.

---

## Notas técnicas

- El armario es un **Tool Cupboard nativo** (`BuildingPrivlidge`), colgado del barco como
  hijo. Rust lo guarda y lo restaura solo porque el `MotorRowboat` guarda el `storageid` en
  su protobuf.
- El decay nativo del barco queda **anulado**: el que decide cuándo se rompe es el plugin.
- El armario está protegido contra la autodestrucción que sufre un `BuildingPrivlidge` cuando
  pasa cerca de una base con otro armario dominante.
- Los barcos y sus armarios **sobreviven reinicios** del servidor.
- El panel de compra no depende del texto del NPC: se engancha en el prefab, así que
  funciona con el cliente en cualquier idioma.

---

## Problemas frecuentes

**Antes de instalar en otro server, corré `bt.check`**
Verifica las 16 APIs internas del juego que usa el plugin y dice cuáles faltan. Si da
`16 OK, 0 faltantes`, el plugin es compatible con esa build del juego.

**El menú no aparece al hablar con el vendedor**
Falta el permiso `buyabletugboats.use`. El plugin lo otorga solo al grupo `default`; si lo
desactivaste, dalo a mano:
```
oxide.grant group default buyabletugboats.use
```

**El texto sale en inglés**
El cliente usa un locale que no está registrado. El plugin cubre `es`, `es-ES`, `es-AR`,
`es-MX`, `es-CL`, `es-CO`, `es-PE`, `es-VE`, `es-UY` y los equivalentes en inglés.

**El barco no aparece en el muelle**
Revisá `bt.spawnpoints` y que los puntos estén del lado del agua. Podés agregar los tuyos con
`bt.addspawnpoint`.

**No me deja cargar más material en el armario**
Está el tope `Capacidad de la caja virtual por material`. Subilo o ponelo en `0` (sin límite).

**El motor no arranca**
Tenés que estar **sentado al timón**. Rust exige un conductor reciente; si te parás, el motor
se apaga solo por diseño.

**El HUD dice "SIN MATERIALES" pero el armario tiene cosas**
Probablemente falte **uno** de los materiales requeridos, o no llegue a la cantidad completa de
un intervalo. El HUD usa el material limitante.

**Cambié el combustible y no lo toma**
Vaciá el tanque primero: el combustible viejo se queda hasta consumirse.

**El armario desapareció**
Actualizá a la última versión: las versiones viejas lo perdían al navegar cerca de una base.

---

## Versión

`1.0.0` — autor: kaos
