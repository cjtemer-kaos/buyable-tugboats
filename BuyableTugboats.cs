using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Facepunch;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;
using Rust;

namespace Oxide.Plugins
{
    /// <summary>
    /// Compra de Tugboats en las aldeas de pescadores (Fishing Village).
    ///
    /// Flujo: el jugador habla con el vendedor de barcos (boat_shopkeeper), elige
    /// "Quiero un Tugboat", se abre la UI, paga los materiales configurados y el
    /// barco aparece en un punto libre del muelle. Queda reservado para el
    /// comprador durante "TiempoDeReclamo" segundos: nadie mas puede montarlo.
    ///
    /// Diferencias con el plugin de referencia (1.3.2):
    ///  - Combustible por la API actual: MotorRowboat.GetFuelSystem().AddFuel().
    ///    El de referencia usa reflexion porque GetFuelContainer() ya no existe.
    ///  - Permisos registrados y chequeados de forma explicita (use / vip / admin).
    ///  - Mensajes en espanol e ingles por lang.
    ///  - Limite por jugador y por servidor con conteo por hook en vez de contar
    ///    toda la red de entidades en cada compra.
    /// </summary>
    [Info("BuyableTugboats", "kaos", "1.0.0")]
    [Description("Compra de Tugboats en Fishing Village con materiales configurables")]
    public class BuyableTugboats : RustPlugin
    {
        #region Constantes
        private const string PERM_USE   = "buyabletugboats.use";
        private const string PERM_VIP   = "buyabletugboats.vip";   // compra gratis
        private const string PERM_ADMIN = "buyabletugboats.admin";

        private const string PREFAB_TUGBOAT = "assets/content/vehicles/boats/tugboat/tugboat.prefab";
        private const string NPC_VENDEDOR   = "boat_shopkeeper";

        private const string UI_OPCION  = "BT.opcion";
        private const string UI_PANEL   = "BT.panel";
        private const string UI_HUD     = "BT.hud";
        private const string UI_MANT    = "BT.mant";
        private const string UI_GESTION = "BT.gestion";
        private const string UI_RADIAL  = "BT.radial";

        // Nombres estables para el config (no usar el enum del juego)
        private const string VILLA_GRANDE = "LargeFishingVillage";
        private const string VILLA_CHICA  = "SmallFishingVillage";
        #endregion

        #region Config
        private Configuracion _config;

        private class Configuracion
        {
            [JsonProperty("Materiales para comprar un Tugboat")]
            public List<Material> Materiales = new List<Material>();

            [JsonProperty("Segundos que el barco queda reservado al comprador")]
            public float TiempoDeReclamo = 300f;

            [JsonProperty("Borrar el barco si no lo reclama a tiempo")]
            public bool BorrarSiNoReclama = false;

            [JsonProperty("Combustible inicial (unidades de low grade)")]
            public int CombustibleInicial = 100;

            [JsonProperty("Máximo de barcos por jugador por wipe [0 = sin límite]")]
            public int LimitePorJugador = 0;

            [JsonProperty("Máximo de Tugboats en el servidor [0 = sin límite]")]
            public int LimiteServidor = 0;

            [JsonProperty("Marcar la ubicación del barco en pantalla al comprar")]
            public bool MarcarUbicacion = true;

            [JsonProperty("Idioma de los mensajes (es / en)")]
            public string Idioma = "es";

            [JsonProperty("Dar el permiso de uso al grupo default automaticamente")]
            public bool DarPermisoAlGrupoDefault = true;

            [JsonProperty("Tipo de combustible del barco (shortname)")]
            public string TipoDeCombustible = "lowgradefuel";

            [JsonProperty("Consumo de combustible por segundo [-1 = el del prefab]")]
            public float ConsumoPorSegundo = -1f;

            [JsonProperty("Posicion del menu de compra - anchorMin")]
            public string MenuAnchorMin = "0.5 0.5";

            [JsonProperty("Posicion del menu de compra - anchorMax")]
            public string MenuAnchorMax = "0.5 0.5";

            [JsonProperty("Posicion del menu de compra - offsetMin")]
            public string MenuOffsetMin = "-470 -107.1";

            [JsonProperty("Posicion del menu de compra - offsetMax")]
            public string MenuOffsetMax = "-50 89.5";

            [JsonProperty("Tecla del menú del timón (NONE = desactivado, JUMP = espacio, DUCK = C, RELOAD = R, MMB)")]
            public string TeclaRadial = "NONE";

            [JsonProperty("Puntos de aparición por aldea (coordenadas locales al monumento)")]
            public Dictionary<string, List<Vector3>> PuntosDeAparicion = new Dictionary<string, List<Vector3>>();

            [JsonProperty("Título de la ventana")]
            public string Titulo = "Tugboat";

            [JsonProperty("Mantenimiento (decay)")]
            public MantenimientoCfg Mantenimiento = new MantenimientoCfg();
        }

        private class MantenimientoCfg
        {
            [JsonProperty("Activo")]
            public bool Activo = true;

            [JsonProperty("Intervalo en segundos")]
            public int IntervaloSegundos = 86400;

            [JsonProperty("Daño por intervalo si NO tiene mantenimiento")]
            public float DanioPorIntervalo = 60f;

            [JsonProperty("Reparación por intervalo si tiene mantenimiento")]
            public float ReparacionPorIntervalo = 25f;

            [JsonProperty("Minutos que tarda en reparar el barco al 100% con materiales")]
            public float MinutosReparacionCompleta = 30f;

            [JsonProperty("Horas que tarda en destruirse el barco SIN materiales [0 = usar el daño por intervalo]")]
            public float HorasParaDestruirseSinMateriales = 48f;

            [JsonProperty("Materiales que consume por intervalo (de la caja del barco)")]
            // vacia a proposito: Json.NET reutiliza la instancia y duplicaria
            // la lista en cada lectura del config. El default va en LoadDefaultConfig.
            public List<Material> MaterialesPorIntervalo = new List<Material>();

            [JsonProperty("Permitir que otros jugadores dañen el barco (PvP)")]
            public bool PermitirPvP = false;

            [JsonProperty("Capacidad de la caja virtual por material [0 = sin límite]")]
            public int CapacidadCajaPorMaterial = 30000;

            [JsonProperty("Posicion de la caja en el barco - X (local, ajustable con bt.caja_pos)")]
            public float CajaX = 0f;

            [JsonProperty("Posicion de la caja en el barco - Y (local)")]
            public float CajaY = 5.1f;

            [JsonProperty("Posicion de la caja en el barco - Z (local)")]
            public float CajaZ = 0.5f;

        }

        private class Material
        {
            [JsonProperty("Shortname")] public string Shortname = "scrap";
            [JsonProperty("Skin")]      public ulong Skin = 0;
            [JsonProperty("Cantidad")]  public int Cantidad = 3000;
        }

        protected override void LoadDefaultConfig()
        {
            _config = new Configuracion
            {
                Materiales = new List<Material>
                {
                    new Material { Shortname = "scrap", Skin = 0, Cantidad = 3000 }
                },
                Mantenimiento = new MantenimientoCfg
                {
                    MaterialesPorIntervalo = new List<Material>
                    {
                        new Material { Shortname = "wood", Skin = 0, Cantidad = 3000 },
                        new Material { Shortname = "metal.fragments", Skin = 0, Cantidad = 1000 }
                    }
                },
                PuntosDeAparicion = new Dictionary<string, List<Vector3>>
                {
                    [VILLA_GRANDE] = new List<Vector3>
                    {
                        new Vector3(17.8f, 1.9f, 33.4f),
                        new Vector3(-6.1f, 1.9f, 38.8f),
                        new Vector3(-44.6f, 1.9f, 20.5f),
                        new Vector3(50.7f, 1.9f, 11.1f),
                        new Vector3(52.3f, 1.9f, -6.2f),
                        new Vector3(34.4f, 1.9f, 31.5f)
                    },
                    [VILLA_CHICA] = new List<Vector3>
                    {
                        new Vector3(6.9f, 1.9f, 51.2f),
                        new Vector3(26.8f, 1.9f, 25.3f),
                        new Vector3(-37.8f, 1.9f, -6.6f),
                        new Vector3(-39.1f, 1.9f, 25.4f)
                    }
                }
            };
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                _config = Config.ReadObject<Configuracion>();
                if (_config == null) throw new JsonException();
            }
            catch
            {
                PrintWarning($"Config de {Name} invalido, se usan los valores por defecto.");
                LoadDefaultConfig();
            }
            SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(_config, true);
        #endregion

        #region Data
        private class Barco
        {
            public ulong Dueno;
            public ulong Equipo;

            // caja virtual de mantenimiento: material -> cantidad.
            // Si el JSON viejo no la trae, queda null y se crea al vuelo.
            public Dictionary<string, int> Caja = new Dictionary<string, int>();

            // ultimo pago del mantenimiento (ticks UTC). 0 = nunca pago, se arranca al cargar.
            public long UltimoPago = 0;

            public Dictionary<string, int> Stock()
            {
                if (Caja == null) Caja = new Dictionary<string, int>();
                return Caja;
            }
        }

        private static class Data
        {
            public static Dictionary<ulong, int> Compras = new Dictionary<ulong, int>();
            public static Dictionary<ulong, Barco> Barcos = new Dictionary<ulong, Barco>();

            public static void Cargar(string nombrePlugin)
            {
                Compras = Interface.Oxide.DataFileSystem.ReadObject<Dictionary<ulong, int>>(nombrePlugin + "/compras")
                          ?? new Dictionary<ulong, int>();
                Barcos = Interface.Oxide.DataFileSystem.ReadObject<Dictionary<ulong, Barco>>(nombrePlugin + "/barcos")
                          ?? new Dictionary<ulong, Barco>();
            }

            public static void Guardar(string nombrePlugin)
            {
                Interface.Oxide.DataFileSystem.WriteObject(nombrePlugin + "/compras", Compras);
                Interface.Oxide.DataFileSystem.WriteObject(nombrePlugin + "/barcos", Barcos);
            }
        }
        #endregion

        #region Ciclo de vida
        private int _tugboatsEnServidor;
        private readonly Dictionary<Tugboat, BasePlayer> _reservados = new Dictionary<Tugboat, BasePlayer>();
        private readonly Dictionary<Tugboat, Timer> _timers = new Dictionary<Tugboat, Timer>();
        private readonly Dictionary<BasePlayer, NPCTalking> _hablando = new Dictionary<BasePlayer, NPCTalking>();
        private readonly Dictionary<BasePlayer, Timer> _hudTimers = new Dictionary<BasePlayer, Timer>();
        private readonly Dictionary<BasePlayer, Tugboat> _barcoDelJugador = new Dictionary<BasePlayer, Tugboat>();

        private void Init()
        {
            permission.RegisterPermission(PERM_USE, this);
            permission.RegisterPermission(PERM_VIP, this);
            permission.RegisterPermission(PERM_ADMIN, this);
            Data.Cargar(Name);
        }

        /// <summary>Otorga el permiso de uso al grupo default para que funcione sin configurar nada.</summary>
        private void OtorgarPermisoPorDefecto()
        {
            if (!_config.DarPermisoAlGrupoDefault) return;
            if (permission.GroupHasPermission("default", PERM_USE)) return;

            permission.GrantGroupPermission("default", PERM_USE, this);
            Puts($"Permiso {PERM_USE} otorgado al grupo 'default' (se puede desactivar en la config).");
        }

        /// <summary>Wipe: se reinicia el contador de compras por jugador.</summary>
        private void OnNewSave(string filename)
        {
            Data.Compras.Clear();
            Data.Guardar(Name);
            PrintWarning("Wipe detectado: contador de compras por jugador reiniciado.");
        }

        private void OnServerInitialized()
        {
            _tugboatsEnServidor = BaseNetworkable.serverEntities.OfType<Tugboat>().Count();
            if (_config.LimiteServidor > 0)
            {
                Subscribe(nameof(OnEntitySpawned));
                Subscribe(nameof(OnEntityKilled));
            }
            OtorgarPermisoPorDefecto();
            IniciarMantenimiento();

            // jugadores que ya estan conectados cuando se carga/recarga el plugin
            foreach (var pl in BasePlayer.activePlayerList) AplicarIdioma(pl);

            // posicion de la caja: manda la config (se ajusta con bt.caja_pos)
            PosicionCaja = new Vector3(_config.Mantenimiento.CajaX, _config.Mantenimiento.CajaY, _config.Mantenimiento.CajaZ);
            ReposicionarCajas();

            if (TeclaABoton(_config.TeclaRadial).HasValue) Subscribe(nameof(OnPlayerInput));
            Puts($"Listo. Tugboats en el servidor: {_tugboatsEnServidor}. Puntos configurados: {PuntosTotales()}. Barcos con dueño: {Data.Barcos.Count}.");
        }

        private void Unload()
        {
            foreach (var p in BasePlayer.activePlayerList)
            {
                DestruirUI(p);
                OcultarHud(p);
                CuiHelper.DestroyUi(p, UI_GESTION);
                CuiHelper.DestroyUi(p, UI_RADIAL);
                CerrarCaja(p);
            }
            foreach (var t in _timers.Values.ToList())
                if (t != null && !t.Destroyed) t.Destroy();

            // La caja es parte del barco (enableSaving): NO se toca al descargar el plugin.
            // Solo se devuelve el filtro nativo, para no dejar delegados apuntando a este plugin.
            foreach (var ent in BaseNetworkable.serverEntities.OfType<Tugboat>().ToList())
            {
                var caja = CajaDeBarco(ent);
                if (caja?.inventory != null) caja.inventory.canAcceptItem = caja.ItemFilter;
            }
            _timers.Clear();
            _reservados.Clear();
            _hablando.Clear();
            _hudTimers.Clear();
            _barcoDelJugador.Clear();

            // devolver el decay vanilla a los barcos que siguen vivos
            foreach (var tug in _barcosVivos.Values)
            {
                if (tug != null && !tug.IsDestroyed)
                    tug.InvokeRandomized(new Action(tug.BoatDecay), 30f, 60f, 6f);
            }
            _barcosVivos.Clear();

            Data.Guardar(Name);
        }

        private int PuntosTotales()
            => _config.PuntosDeAparicion?.Values.Sum(l => l?.Count ?? 0) ?? 0;
        #endregion

        #region Permisos
        private bool PuedeUsar(BasePlayer p)
            => p != null && (permission.UserHasPermission(p.UserIDString, PERM_USE)
                          || permission.UserHasPermission(p.UserIDString, PERM_ADMIN));

        private bool EsVip(BasePlayer p) => permission.UserHasPermission(p.UserIDString, PERM_VIP);

        private bool EsAdmin(BasePlayer p)
            => p != null && (p.IsAdmin || permission.UserHasPermission(p.UserIDString, PERM_ADMIN));
        #endregion

        #region Mensajes
        protected override void LoadDefaultMessages()
        {
            // "en" es la base: Oxide resuelve por jugador (idioma del cliente) y si no
            // hay traduccion cae aca. Nada del plugin mira texto de la conversacion del
            // NPC, asi que funciona igual con el cliente en cualquier idioma.
            var mensajesEs = new Dictionary<string, string>
            {
                ["SinVendedor"]        = "No hay un vendedor de barcos cerca.",
                ["SinPunto"]           = "No hay lugar libre en el muelle para tu Tugboat.",
                ["SinMateriales"]      = "No tenés los materiales necesarios para construir la embarcación.",
                ["Comprado"]           = "Tu Tugboat fue construido. Está esperando en el muelle.",
                ["PistaCaja"]          = "Pista: abrí /barco -> CAJA DE MANTENIMIENTO y cargá madera ahí, o el barco se deteriora.",
                ["RadialTitulo"]       = "TUGBOAT",
                ["RadialMant"]         = "MANTENIMIENTO",
                ["RadialVida"]         = "Vida: {0}%",
                ["RadialMantOk"]       = "Materiales: OK",
                ["RadialMantNo"]       = "Materiales: FALTAN",
                ["PistaRadial"]        = "Menú del timón: apretá {0} para mantenimiento, motor y luces.",
                ["BotonCaja"]          = "CAJA DE MANTENIMIENTO",
                ["CajaTitulo"]         = "CAJA DE MANTENIMIENTO",
                ["CajaAyuda"]          = "El barco consume {0} cada {1}s mientras tenga materiales.",
                ["NoEsTuyo"]           = "Este barco no es tuyo.",
                ["CajaEnCaja"]         = "En caja: {0}",
                ["CajaAlcanza"]        = "Alcanza {0} intervalo(s) (~{1} min)",
                ["CajaVacia"]          = "Vacía - el barco se está deteriorando",
                ["CajaTodo"]           = "TODO",
                ["CajaRetirarTodo"]    = "RETIRAR TODO",
                ["CajaLlena"]          = "La caja está llena ({0}).",
                ["CajaSinItem"]        = "No tenés {0} en el inventario.",
                ["TeclaJump"]          = "ESPACIO",
                ["TeclaDuck"]          = "C",
                ["TeclaSprint"]        = "CTRL",
                ["TeclaReload"]        = "R",
                ["TeclaRmb"]           = "CLICK DERECHO",
                ["TeclaMmb"]           = "RUEDA",
                ["Reservado"]          = "Tenés {0} segundos para reclamarlo: entrá al asiento del conductor.",
                ["Reclamado"]          = "Tugboat reclamado.",
                ["Expirado"]           = "Se te acabó el tiempo para reclamar el Tugboat.",
                ["LimiteJugador"]      = "Ya compraste el máximo de barcos este wipe ({0}).",
                ["LimiteServidor"]     = "El servidor alcanzó el máximo de Tugboats permitido.",
                ["NoPermiso"]          = "No tenés permiso para usar esto.",
                ["DisableNoclip"]      = "Desactiva el noclip para usar este comando.",
                ["AyudaSpawn"]         = "/bt.spawnpoints (muestra los puntos cercanos) - /bt.addspawnpoint (agrega el tuyo)",
                ["PuntoAgregado"]      = "Punto agregado a {0}: {1}",
                ["NoVilla"]            = "No estás cerca de una Fishing Village.",
                ["Ventana"]            = "Quiero un Tugboat",
                ["NecesitasBarco"]     = "Tenés que estar manejando un Tugboat para abrir la gestión.",
                ["SinCombustible"]     = "Sin combustible suficiente: el motor no arranca.",
                ["TanqueLleno"]        = "Tanque completo: {0}/{1}.",
                ["MatNecesarios"]      = "Materiales necesarios:",
                ["Construir"]          = "CONSTRUIR",
                ["Gestion"]            = "GESTIÓN DEL TUGBOAT",
                ["GestionDueno"]       = "Dueño: {0}",
                ["SinDueno"]           = "sin dueño",
                ["GestionCombustible"] = "Combustible: {0}/{1}",
                ["GestionEstado"]      = "Motor: {0}    Luces: {1}    Vida: {2}%",
                ["GestionMantSi"]      = "Mantenimiento: OK - en la caja: {0} ({1} intervalo/s restantes)",
                ["GestionMantNo"]      = "Mantenimiento: SIN MATERIALES - pierde {0} HP cada {1}s",
                ["InfoComandos"]       = "/caja abre la caja   /motor motor   /luces luces   /barco ui (panel en prueba)",
                ["HudCombustible"]     = "Combustible  {0}/{1}  ({2}%)",
                ["HudMotor"]           = "Motor: {0}",
                ["HudLuces"]           = "Luces: {0}",
                ["Encendido"]          = "ENCENDIDO",
                ["Apagado"]            = "apagado",
                ["On"]                 = "ON",
                ["Off"]                = "OFF",
                ["HudMantTitulo"]      = "MANTENIMIENTO",
                ["HudMantSi"]          = "Mant: OK",
                ["HudMantNo"]          = "Mant: SIN MATERIALES",
                ["BotonMotor"]         = "MOTOR {0}",
                ["BotonLuces"]         = "LUCES {0}",
                ["BotonRecargar"]      = "RECARGAR (admin)",
                ["BotonCerrar"]        = "CERRAR",
                ["BotonVolver"]        = "VOLVER"
            };

            // Oxide no degrada "es-ES" a "es": hay que registrar cada locale hispano.
            foreach (var loc in new[] { "es", "es-ES", "es-AR", "es-MX", "es-CL", "es-CO", "es-PE", "es-VE", "es-UY" })
                lang.RegisterMessages(mensajesEs, this, loc);

            var mensajesEn = new Dictionary<string, string>
            {
                ["SinVendedor"]        = "There is no boat vendor nearby.",
                ["SinPunto"]           = "There is no free spot at the dock for your Tugboat.",
                ["SinMateriales"]      = "You don't have the required materials to build the boat.",
                ["Comprado"]           = "Your Tugboat has been built. It is waiting at the dock.",
                ["PistaCaja"]          = "Tip: open /barco -> MAINTENANCE BOX and load wood there, or the boat decays.",
                ["RadialTitulo"]       = "TUGBOAT",
                ["RadialMant"]         = "MAINTENANCE",
                ["RadialVida"]         = "Health: {0}%",
                ["RadialMantOk"]       = "Materials: OK",
                ["RadialMantNo"]       = "Materials: MISSING",
                ["PistaRadial"]        = "Helm menu: press {0} for maintenance, engine and lights.",
                ["BotonCaja"]          = "MAINTENANCE BOX",
                ["CajaTitulo"]         = "MAINTENANCE BOX",
                ["CajaAyuda"]          = "The boat consumes {0} every {1}s while it has materials.",
                ["NoEsTuyo"]           = "This boat isn't yours.",
                ["CajaEnCaja"]         = "In box: {0}",
                ["CajaAlcanza"]        = "Lasts {0} interval(s) (~{1} min)",
                ["CajaVacia"]          = "Empty - the boat is decaying",
                ["CajaTodo"]           = "ALL",
                ["CajaRetirarTodo"]    = "TAKE ALL",
                ["CajaLlena"]          = "The box is full ({0}).",
                ["CajaSinItem"]        = "You have no {0} in your inventory.",
                ["TeclaJump"]          = "SPACE",
                ["TeclaDuck"]          = "C",
                ["TeclaSprint"]        = "CTRL",
                ["TeclaReload"]        = "R",
                ["TeclaRmb"]           = "RIGHT CLICK",
                ["TeclaMmb"]           = "MIDDLE CLICK",
                ["Reservado"]          = "You have {0} seconds to claim it: get into the driver seat.",
                ["Reclamado"]          = "Tugboat claimed.",
                ["Expirado"]           = "You ran out of time to claim the Tugboat.",
                ["LimiteJugador"]      = "You already bought the maximum number of boats this wipe ({0}).",
                ["LimiteServidor"]     = "The server reached the maximum number of Tugboats.",
                ["NoPermiso"]          = "You don't have permission to use this.",
                ["DisableNoclip"]      = "Disable noclip to use this command.",
                ["AyudaSpawn"]         = "/bt.spawnpoints (shows nearby points) - /bt.addspawnpoint (adds yours)",
                ["PuntoAgregado"]      = "Spawn point added to {0}: {1}",
                ["NoVilla"]            = "You are not near a Fishing Village.",
                ["Ventana"]            = "I want a Tugboat",
                ["NecesitasBarco"]     = "You must be driving a Tugboat to open the management panel.",
                ["SinCombustible"]     = "Not enough fuel: the engine won't start.",
                ["TanqueLleno"]        = "Tank full: {0}/{1}.",
                ["MatNecesarios"]      = "Required materials:",
                ["Construir"]          = "BUILD",
                ["Gestion"]            = "TUGBOAT MANAGEMENT",
                ["GestionDueno"]       = "Owner: {0}",
                ["SinDueno"]           = "no owner",
                ["GestionCombustible"] = "Fuel: {0}/{1}",
                ["GestionEstado"]      = "Engine: {0}    Lights: {1}    Health: {2}%",
                ["GestionMantSi"]      = "Maintenance: OK - box: {0} ({1} interval(s) left)",
                ["GestionMantNo"]      = "Maintenance: NO MATERIALS - loses {0} HP every {1}s",
                ["InfoComandos"]       = "/caja open the crate   /motor engine   /luces lights   /barco ui (panel in test)",
                ["HudCombustible"]     = "Fuel  {0}/{1}  ({2}%)",
                ["HudMotor"]           = "Engine: {0}",
                ["HudLuces"]           = "Lights: {0}",
                ["Encendido"]          = "ON",
                ["Apagado"]            = "off",
                ["On"]                 = "ON",
                ["Off"]                = "OFF",
                ["HudMantTitulo"]      = "UPKEEP",
                ["HudMantSi"]          = "Maint: OK",
                ["HudMantNo"]          = "Maint: NO MATERIALS",
                ["BotonMotor"]         = "ENGINE {0}",
                ["BotonLuces"]         = "LIGHTS {0}",
                ["BotonRecargar"]      = "REFUEL (admin)",
                ["BotonCerrar"]        = "CLOSE",
                ["BotonVolver"]        = "BACK"
            };

            foreach (var loc in new[] { "en", "en-US", "en-GB", "en-AU" })
                lang.RegisterMessages(mensajesEn, this, loc);
        }

        private string T(BasePlayer p, string clave, params object[] args)
        {
            var txt = lang.GetMessage(clave, this, p?.UserIDString);
            return args != null && args.Length > 0 ? string.Format(txt, args) : txt;
        }

        /// <summary>Fija el idioma del jugador para que los mensajes no salgan en ingles por defecto.</summary>
        private void AplicarIdioma(BasePlayer p)
        {
            if (p == null || string.IsNullOrEmpty(_config.Idioma)) return;
            lang.SetLanguage(p.UserIDString, _config.Idioma);
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            AplicarIdioma(player);
        }
        #endregion

        #region Hablar con el vendedor
        private void OnNpcConversationStart(NPCTalking npc, BasePlayer player, ConversationData data)
        {
            if (!PuedeUsar(player)) return;
            _hablando[player] = npc;

            // Al empezar NO se muestra nada: el menu del tugboat aparece cuando el jugador
            // elige una opcion del dialogo (ver OnNpcConversationRespond), como el original.
        }

        private void OnNpcConversationEnded(NPCTalking npc, BasePlayer player)
        {
            DestruirUI(player);
            _hablando.Remove(player);
        }

        private void OnNpcConversationRespond(NPCTalking npc, BasePlayer player, ConversationData data,
                                              ConversationData.AbstractSpeechNodeData speechNode, int responseIndex)
        {
            if (!PuedeUsar(player)) return;

            PrintWarning($"bt.conv: respondio {player?.displayName} npc={npc?.ShortPrefabName} idx={responseIndex}");

            if (npc == null || npc.ShortPrefabName != NPC_VENDEDOR) return;

            // El original busca la frase "buy a boat" en ingles y por eso no funciona con el
            // cliente en otro idioma. Aca se muestra al elegir CUALQUIER opcion del vendedor:
            // si elige salir, el dialogo se cierra y OnNpcConversationEnded limpia el panel.
            MostrarPanel(player);
        }
        #endregion

        #region UI
        private void DestruirUI(BasePlayer p)
        {
            if (p == null) return;
            CuiHelper.DestroyUi(p, UI_OPCION);
            CuiHelper.DestroyUi(p, UI_PANEL);
        }

        private void CmdCerrar(ConsoleSystem.Arg arg) => DestruirUI(arg.Player());

        private void MostrarPanel(BasePlayer p)
        {
            var c = new CuiElementContainer();
            c.Add(new CuiPanel
            {
                CursorEnabled = true,
                Image = { Color = "0.1226 0.1221 0.1221 0.8431" },
                RectTransform =
                {
                    AnchorMin = _config.MenuAnchorMin,
                    AnchorMax = _config.MenuAnchorMax,
                    OffsetMin = _config.MenuOffsetMin,
                    OffsetMax = _config.MenuOffsetMax
                }
            }, "Overlay", UI_PANEL);

            c.Add(new CuiElement
            {
                Parent = UI_PANEL,
                Components =
                {
                    new CuiTextComponent { Text = _config.Titulo, Font = "robotocondensed-bold.ttf", FontSize = 16, Align = TextAnchor.MiddleCenter, Color = "0.85 0.83 0.79 1" },
                    new CuiRectTransformComponent { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-150 64", OffsetMax = "150 84" }
                }
            });

            c.Add(new CuiElement
            {
                Parent = UI_PANEL,
                Components =
                {
                    new CuiTextComponent { Text = T(p, "MatNecesarios"), Font = "robotocondensed-regular.ttf", FontSize = 11, Align = TextAnchor.MiddleLeft, Color = "0.75 0.74 0.73 1" },
                    new CuiRectTransformComponent { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-150 38", OffsetMax = "150 56" }
                }
            });

            int col = 0, fila = 0;
            foreach (var m in _config.Materiales)
            {
                var def = ItemManager.FindItemDefinition(m.Shortname);
                var itemId = def?.itemid ?? 0;

                var nombre = $"BT.item_{col}_{fila}";
                c.Add(new CuiElement
                {
                    Name = nombre,
                    Parent = UI_PANEL,
                    Components =
                    {
                        new CuiImageComponent { Color = "1 1 1 1", ItemId = itemId, SkinId = m.Skin },
                        new CuiRectTransformComponent { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5",
                            OffsetMin = $"{-150 + col * 110} {4 - fila * 38}", OffsetMax = $"{(-150 + col * 110) + 32} {36 - fila * 38}" }
                    }
                });

                c.Add(new CuiElement
                {
                    Parent = nombre,
                    Components =
                    {
                        new CuiTextComponent { Text = $"x{m.Cantidad}", Font = "robotocondensed-regular.ttf", FontSize = 12, Align = TextAnchor.MiddleLeft, Color = "1 1 1 1" },
                        new CuiRectTransformComponent { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "19 -16", OffsetMax = "67 16" }
                    }
                });

                if (++col > 2) { col = 0; fila++; }
            }

            c.Add(new CuiButton
            {
                Button = { Color = "0.3765 0.4471 0.2118 1", Command = "bt.comprar" },
                Text = { Text = T(p, "Construir"), Font = "robotocondensed-bold.ttf", FontSize = 14, Align = TextAnchor.MiddleCenter, Color = "0.82 0.83 0.76 1" },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-60 -84", OffsetMax = "60 -58" }
            }, UI_PANEL, "btn_comprar");

            c.Add(new CuiButton
            {
                Button = { Color = "0.6784 0.2157 0 1", Command = "bt.cerrar" },
                Text = { Text = "X", Font = "robotcondensed-bold.ttf", FontSize = 10, Align = TextAnchor.MiddleCenter, Color = "0.97 0.91 0.87 1" },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "140 78", OffsetMax = "156 94" }
            }, UI_PANEL, "btn_cerrar");

            CuiHelper.DestroyUi(p, UI_PANEL);
            CuiHelper.AddUi(p, c);
        }
        #endregion

        #region Compra
        [ConsoleCommand("bt.comprar")]
        private void CmdComprar(ConsoleSystem.Arg arg)
        {
            var p = arg.Player();
            if (p == null || !PuedeUsar(p)) return;

            if (_config.LimitePorJugador > 0)
            {
                int comprados;
                Data.Compras.TryGetValue(p.userID, out comprados);
                if (comprados >= _config.LimitePorJugador)
                {
                    PrintToChat(p, T(p, "LimiteJugador", _config.LimitePorJugador));
                    return;
                }
            }

            if (_config.LimiteServidor > 0 && _tugboatsEnServidor >= _config.LimiteServidor)
            {
                PrintToChat(p, T(p, "LimiteServidor"));
                return;
            }

            DestruirUI(p);

            // el vendedor tiene que estar cerca (evita llamar el comando desde el otro lado del mapa)
            var vendedores = BuscarEntidades<NPCTalking>(p.transform.position, 5f);
            bool hayVendedor = vendedores.Any(x => x != null && x.ShortPrefabName == NPC_VENDEDOR);

            if (!hayVendedor)
            {
                PrintToChat(p, T(p, "SinVendedor"));
                return;
            }

            var villa = VillaMasCerca(p.transform.position);
            if (villa == null)
            {
                PrintToChat(p, T(p, "NoVilla"));
                return;
            }

            var tipo = EsVillaGrande(villa) ? VILLA_GRANDE : VILLA_CHICA;
            var punto = PuntoLibre(villa, tipo);
            if (!punto.HasValue)
            {
                PrintToChat(p, T(p, "SinPunto"));
                return;
            }

            if (!EsVip(p) && !TomarMateriales(p))
            {
                PrintToChat(p, T(p, "SinMateriales"));
                return;
            }

            SpawnTugboat(p, villa, punto.Value);
        }

        private void SpawnTugboat(BasePlayer p, MonumentInfo villa, Vector3 pos)
        {
            var rot = Quaternion.LookRotation((pos - villa.transform.position).normalized);
            var tug = GameManager.server.CreateEntity(PREFAB_TUGBOAT, pos, rot) as Tugboat;

            if (tug == null)
            {
                PrintError("No se pudo crear el prefab del Tugboat.");
                return;
            }

            tug.Spawn();

            NextTick(() =>
            {
                if (tug == null || tug.IsDestroyed) return;
                CargarCombustible(tug);
                RegistrarDueno(tug, p);
                ReservarPara(tug, p);
            });

            int previos;
            Data.Compras.TryGetValue(p.userID, out previos);
            Data.Compras[p.userID] = previos + 1;
            Data.Guardar(Name);

            if (_config.LimiteServidor > 0) _tugboatsEnServidor++;

            if (_config.MarcarUbicacion)
                MarcarEnPantalla(p, pos, "<size=20>Tugboat</size>");

            AvisoMantenimiento(p);
        }

        /// <summary>Aviso de como se mantiene vivo el barco: sin caja con materiales decae.</summary>
        private void AvisoMantenimiento(BasePlayer p)
        {
            if (_config.Mantenimiento == null || !_config.Mantenimiento.Activo) return;
            PrintToChat(p, T(p, "PistaCaja"));
        }

        /// <summary>API actual: MotorRowboat.GetFuelSystem() devuelve IFuelSystem, con AddFuel(int).</summary>
        private void CargarCombustible(Tugboat tug)
        {
            if (_config.CombustibleInicial <= 0) return;

            try
            {
                var sistema = tug.GetFuelSystem();
                if (sistema == null)
                {
                    PrintWarning("El Tugboat no expone GetFuelSystem(); queda sin combustible inicial.");
                    return;
                }
                sistema.AddFuel(_config.CombustibleInicial);
            }
            catch (Exception e)
            {
                PrintError($"No se pudo cargar combustible: {e.Message}");
            }
        }
        #endregion

        #region Materiales
        private bool TomarMateriales(BasePlayer p)
        {
            // 1) verificar que alcanza sin tocar nada
            foreach (var m in _config.Materiales)
            {
                int total = 0;
                foreach (var item in ItemsDelJugador(p))
                {
                    if (item.info.shortname == m.Shortname && (m.Skin == 0 || item.skin == m.Skin))
                        total += item.amount;
                }
                if (total < m.Cantidad) return false;
            }

            // 2) cobrar
            foreach (var m in _config.Materiales)
            {
                int restante = m.Cantidad;
                foreach (var item in ItemsDelJugador(p))
                {
                    if (restante <= 0) break;
                    if (item.info.shortname != m.Shortname) continue;
                    if (m.Skin != 0 && item.skin != m.Skin) continue;

                    int sacar = Math.Min(item.amount, restante);
                    if (sacar >= item.amount) item.Remove();
                    else item.UseItem(sacar);
                    restante -= sacar;
                }
            }
            return true;
        }

        private static List<Item> ItemsDelJugador(BasePlayer p)
        {
            var lista = new List<Item>();
            if (p?.inventory == null) return lista;
            if (p.inventory.containerMain != null) lista.AddRange(p.inventory.containerMain.itemList);
            if (p.inventory.containerBelt != null) lista.AddRange(p.inventory.containerBelt.itemList);
            if (p.inventory.containerWear != null) lista.AddRange(p.inventory.containerWear.itemList);
            return lista;
        }
        #endregion

        #region Reserva y proteccion
        private void ReservarPara(Tugboat tug, BasePlayer p)
        {
            _reservados[tug] = p;
            DestruirTimer(tug);

            _timers[tug] = timer.Once(_config.TiempoDeReclamo, () =>
            {
                if (tug == null || tug.IsDestroyed) { QuitarReserva(tug); return; }

                BasePlayer dueno;
                if (_reservados.TryGetValue(tug, out dueno) && dueno != null)
                {
                    if (_config.BorrarSiNoReclama)
                    {
                        PrintToChat(dueno, T(dueno, "Expirado"));
                        tug.Invoke(tug.KillMessage, 0.01f);
                    }
                }
                QuitarReserva(tug);
            });

            PrintToChat(p, T(p, "Comprado"));
            if (_config.TiempoDeReclamo > 0)
                PrintToChat(p, T(p, "Reservado", (int)_config.TiempoDeReclamo));
        }

        private object CanMountEntity(BasePlayer p, BaseMountable asiento)
        {
            var tug = asiento?.GetParentEntity() as Tugboat;
            if (tug == null) return null;

            // dueño o su equipo; admin siempre
            if (!PuedeAcceder(p, tug)) return false;

            // reserva temporal del que acaba de comprar
            BasePlayer duenoReserva;
            if (_reservados.TryGetValue(tug, out duenoReserva) && duenoReserva != p) return false;

            return null;
        }

        // Al montar el dueno, se libera la reserva.
        private void OnPlayerMounted(BaseMountable asiento, BasePlayer p)
        {
            var tug = asiento?.GetParentEntity() as Tugboat;
            if (tug == null) return;

            BasePlayer dueno;
            if (_reservados.TryGetValue(tug, out dueno) && dueno == p)
            {
                QuitarReserva(tug);
                PrintToChat(p, T(p, "Reclamado"));
            }

            // HUD pasivo solo para el que maneja
            if (tug.IsDriver(p))
            {
                _barcoDelJugador[p] = tug;
                MostrarHud(p, tug);

                var tecla = TeclaABoton(_config.TeclaRadial);
                if (tecla.HasValue)
                    PrintToChat(p, T(p, "PistaRadial", _config.TeclaRadial.ToUpperInvariant()));
            }
        }

        private void OnPlayerDismounted(BaseMountable asiento, BasePlayer p)
        {
            OcultarHud(p);
            CuiHelper.DestroyUi(p, UI_GESTION);
            CuiHelper.DestroyUi(p, UI_RADIAL);
            CerrarCaja(p);
            _barcoDelJugador.Remove(p);
        }

        private void QuitarReserva(Tugboat tug)
        {
            if (tug == null) return;
            DestruirTimer(tug);
            _reservados.Remove(tug);
        }

        private void DestruirTimer(Tugboat tug)
        {
            Timer t;
            if (tug == null || !_timers.TryGetValue(tug, out t)) return;
            if (t != null && !t.Destroyed) t.Destroy();
            _timers.Remove(tug);
        }
        #endregion

        #region Menu radial del timon
        // El radial nativo del timon lo dibuja el cliente y NO se puede extender desde
        // el servidor (ProtoBuf.CustomPie existe pero ningun ensamblado del server lo usa).
        // Se replica uno propio con CUI, con la casilla de mantenimiento adentro.
        private void OnPlayerInput(BasePlayer p, InputState input)
        {
            if (p == null || input == null) return;

            var boton = TeclaABoton(_config.TeclaRadial);
            if (!boton.HasValue) return;
            if (!input.WasJustReleased(boton.Value)) return;

            if (p.IsDead()) return;
            if (p.inventory != null && p.inventory.loot != null && p.inventory.loot.IsLooting()) return;

            var tug = BarcoQueManeja(p);
            if (tug == null) return;

            MostrarRadial(p, tug);
        }

        private static BUTTON? TeclaABoton(string tecla)
        {
            switch ((tecla ?? "").Trim().ToUpperInvariant())
            {
                case "JUMP":   case "SPACE":  case "ESPACIO": return BUTTON.JUMP;
                case "DUCK":   case "C":                      return BUTTON.DUCK;
                case "SPRINT": case "CTRL":                   return BUTTON.SPRINT;
                case "RELOAD": case "R":                      return BUTTON.RELOAD;
                case "RMB":    case "FIRE_SECONDARY":         return BUTTON.FIRE_SECONDARY;
                case "MMB":    case "FIRE_THIRD":             return BUTTON.FIRE_THIRD;
                default:                                      return null;   // NONE
            }
        }

        /// <summary>Nombre de la tecla para mostrar en el chat, en el idioma del jugador.</summary>
        private string EtiquetaTecla(BasePlayer p)
        {
            switch ((_config.TeclaRadial ?? "").Trim().ToUpperInvariant())
            {
                case "DUCK":   case "C":      return T(p, "TeclaDuck");
                case "SPRINT": case "CTRL":   return T(p, "TeclaSprint");
                case "RELOAD": case "R":      return T(p, "TeclaReload");
                case "RMB":    case "FIRE_SECONDARY": return T(p, "TeclaRmb");
                case "MMB":    case "FIRE_THIRD":     return T(p, "TeclaMmb");
                default:                      return T(p, "TeclaJump");
            }
        }

        private Tugboat BarcoQueManeja(BasePlayer p)
        {
            if (p == null) return null;

            Tugboat tug;
            if (_barcoDelJugador.TryGetValue(p, out tug) && tug != null && !tug.IsDestroyed && tug.IsDriver(p))
                return tug;

            var asiento = p.GetMounted() as BaseMountable;
            var montado = asiento?.GetParentEntity() as Tugboat;
            if (montado != null && !montado.IsDestroyed && montado.IsDriver(p))
                return montado;

            return null;
        }

        /// <summary>Formato invariante: CUI solo entiende punto decimal y el server
        /// puede correr con cultura es-AR.</summary>
        private static string N(float v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        private void MostrarRadial(BasePlayer p, Tugboat tug)
        {
            if (p == null || tug == null) return;

            bool mantenido = TieneMantenimiento(tug);
            float vidaPct = tug.MaxHealth() > 0f ? (tug.health / tug.MaxHealth()) * 100f : 0f;

            var c = new CuiElementContainer();
            c.Add(new CuiPanel
            {
                CursorEnabled = true,
                Image = { Color = "0.03 0.04 0.05 0.45" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, "Overlay", UI_RADIAL);

            // fondo clickeable: cualquier click fuera de las casillas cierra el menu
            c.Add(new CuiButton
            {
                Button = { Color = "1 1 1 0", Command = "bt.radial_cerrar" },
                Text = { Text = " " },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, UI_RADIAL, "bt_rad_fondo");

            Agregar(c, Texto(T(p, "RadialTitulo"), 13, "robotocondensed-bold.ttf", "0.85 0.82 0.75 1", TextAnchor.UpperCenter), UI_RADIAL, "bt_rad_tit",
                  "0.5 0.5", "0.5 0.5", "-240 86", "240 112");

            Agregar(c, Texto(T(p, "RadialVida", vidaPct.ToString("0")), 12, "robotocondensed-regular.ttf", "0.86 0.86 0.84 1", TextAnchor.UpperCenter), UI_RADIAL, "bt_rad_vida",
                  "0.5 0.5", "0.5 0.5", "-240 60", "240 84");

            Agregar(c, Texto(mantenido ? T(p, "RadialMantOk") : T(p, "RadialMantNo"), 11, "robotocondensed-regular.ttf",
                      mantenido ? "0.6 0.85 0.55 1" : "0.95 0.45 0.35 1", TextAnchor.UpperCenter), UI_RADIAL, "bt_rad_mat",
                  "0.5 0.5", "0.5 0.5", "-240 36", "240 60");

            // arriba: mantenimiento (abre el panel de gestion)
            Casilla(c, T(p, "RadialMant"), "bt.radial_mant",
                    mantenido ? "0.24 0.42 0.2 0.95" : "0.52 0.22 0.12 0.95",
                    0f, 175f, 220f, 62f, 14);

            // izquierda: motor
            Casilla(c, T(p, "BotonMotor", T(p, tug.EngineOn() ? "Off" : "On")), "bt.radial_motor",
                    "0.27 0.35 0.19 0.95", -255f, 0f, 170f, 58f, 12);

            // derecha: luces
            Casilla(c, T(p, "BotonLuces", T(p, tug.LightsAreOn ? "Off" : "On")), "bt.radial_luces",
                    "0.19 0.31 0.42 0.95", 255f, 0f, 170f, 58f, 12);

            // abajo: cerrar
            Casilla(c, T(p, "BotonCerrar"), "bt.radial_cerrar",
                    "0.45 0.16 0.11 0.95", 0f, -175f, 170f, 50f, 12);

            CuiHelper.DestroyUi(p, UI_RADIAL);
            CuiHelper.AddUi(p, c);
        }

        private void Casilla(CuiElementContainer c, string texto, string comando, string color,
                             float x, float y, float ancho, float alto, int fuente)
        {
            c.Add(new CuiButton
            {
                Button = { Color = color, Command = comando },
                Text = { Text = texto, Font = "robotocondensed-bold.ttf", FontSize = fuente, Align = TextAnchor.MiddleCenter, Color = "0.96 0.95 0.92 1" },
                RectTransform =
                {
                    AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5",
                    OffsetMin = $"{N(x - ancho / 2f)} {N(y - alto / 2f)}",
                    OffsetMax = $"{N(x + ancho / 2f)} {N(y + alto / 2f)}"
                }
            }, UI_RADIAL);
        }

        [ConsoleCommand("bt.radial_cerrar")]
        private void CmdRadialCerrar(ConsoleSystem.Arg arg)
        {
            var p = arg.Player();
            if (p != null) CuiHelper.DestroyUi(p, UI_RADIAL);
        }

        [ConsoleCommand("bt.radial_mant")]
        private void CmdRadialMant(ConsoleSystem.Arg arg)
        {
            var p = arg.Player();
            if (p == null) return;

            var tug = BarcoQueManeja(p);
            if (tug == null) return;

            CuiHelper.DestroyUi(p, UI_RADIAL);
            _barcoDelJugador[p] = tug;
            DibujarGestion(p, tug);
        }

        [ConsoleCommand("bt.radial_motor")]
        private void CmdRadialMotor(ConsoleSystem.Arg arg)
        {
            var p = arg.Player();
            if (p == null) return;

            var tug = BarcoQueManeja(p);
            if (tug == null) return;

            AlternarMotor(p, tug);
            MostrarRadial(p, tug);
        }

        [ConsoleCommand("bt.radial_luces")]
        private void CmdRadialLuces(ConsoleSystem.Arg arg)
        {
            var p = arg.Player();
            if (p == null) return;

            var tug = BarcoQueManeja(p);
            if (tug == null) return;

            AlternarLuces(p, tug);
            MostrarRadial(p, tug);
        }

        [ChatCommand("timon")]
        private void CmdTimon(BasePlayer p, string cmd, string[] args)
        {
            var tug = BarcoQueManeja(p);
            if (tug == null)
            {
                PrintToChat(p, T(p, "NecesitasBarco"));
                return;
            }
            MostrarRadial(p, tug);
        }
        #endregion

        #region HUD y gestion del barco
        private void MostrarHud(BasePlayer p, Tugboat tug)
        {
            if (p == null || tug == null) return;
            OcultarHud(p);

            _hudTimers[p] = timer.Repeat(1f, 0, () =>
            {
                if (p == null || !p.IsConnected || tug == null || tug.IsDestroyed || !tug.IsDriver(p))
                {
                    OcultarHud(p);
                    return;
                }
                DibujarHud(p, tug);
            });

            DibujarHud(p, tug);
        }

        private void OcultarHud(BasePlayer p)
        {
            if (p == null) return;
            Timer t;
            if (_hudTimers.TryGetValue(p, out t) && t != null && !t.Destroyed) t.Destroy();
            _hudTimers.Remove(p);
            CuiHelper.DestroyUi(p, UI_HUD);
        }

        private void DibujarHud(BasePlayer p, Tugboat tug)
        {
            var fs = tug.GetFuelSystem();
            int actual = fs != null ? fs.GetFuelAmount() : 0;
            int capacidad = fs != null ? fs.GetFuelCapacity() : 0;
            float frac = fs != null ? fs.GetFuelFraction() : 0f;
            if (frac < 0f) frac = 0f;
            if (frac > 1f) frac = 1f;

            string colorBarra = frac > 0.5f ? "0.35 0.72 0.34 1" : (frac > 0.2f ? "0.85 0.72 0.2 1" : "0.82 0.25 0.2 1");

            var c = new CuiElementContainer();
            c.Add(new CuiPanel
            {
                CursorEnabled = false,
                Image = { Color = "0.07 0.08 0.09 0.78" },
                RectTransform = { AnchorMin = "0.82 0.9", AnchorMax = "0.82 0.9", OffsetMin = "-210 -126", OffsetMax = "0 0" }
            }, "Overlay", UI_HUD);

            Agregar(c, Texto("Tugboat   [/barco]", 11, "robotocondensed-bold.ttf", "0.85 0.82 0.75 1", TextAnchor.MiddleLeft), UI_HUD, "bt_t1",
                  "0 0", "0 0", "10 102", "200 122");

            Agregar(c, Texto(T(p, "HudCombustible", actual, capacidad, (int)(frac * 100)), 10, "robotocondensed-regular.ttf", "0.78 0.77 0.74 1", TextAnchor.MiddleLeft), UI_HUD, "bt_t2",
                  "0 0", "0 0", "10 78", "200 98");

            c.Add(new CuiPanel { Image = { Color = "0.2 0.2 0.2 0.9" }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 0", OffsetMin = "10 68", OffsetMax = "200 80" } },
                  UI_HUD, "bt_barra_fondo");

            c.Add(new CuiPanel { Image = { Color = colorBarra }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 0", OffsetMin = "10 68", OffsetMax = $"{(10 + 190 * frac).ToString("0")} 80" } },
                  UI_HUD, "bt_barra_fill");

            Agregar(c, Texto(T(p, "HudMotor", T(p, tug.EngineOn() ? "Encendido" : "Apagado")), 10, "robotocondensed-regular.ttf", "0.78 0.77 0.74 1", TextAnchor.MiddleLeft), UI_HUD, "bt_t3",
                  "0 0", "0 0", "10 46", "200 64");

            Agregar(c, Texto(T(p, "HudLuces", T(p, tug.LightsAreOn ? "On" : "Off")), 10, "robotocondensed-regular.ttf", "0.78 0.77 0.74 1", TextAnchor.MiddleLeft), UI_HUD, "bt_t4",
                  "0 0", "0 0", "10 28", "200 46");

            // mantenimiento: estado + tiempo que falta para el proximo pago
            bool mantenido = TieneMantenimiento(tug);
            double min = MinutosParaPago(tug);
            string tiempo = min >= 60
                ? $"{(int)(min / 60)}h {(int)(min % 60)}m"
                : $"{(int)min}m";

            Agregar(c, Texto($"{T(p, mantenido ? "HudMantSi" : "HudMantNo")}   {tiempo}", 10,
                      "robotocondensed-regular.ttf",
                      mantenido ? "0.6 0.8 0.55 1" : "0.9 0.45 0.35 1",
                      TextAnchor.MiddleLeft), UI_HUD, "bt_t5",
                  "0 0", "0 0", "10 6", "200 26");

            CuiHelper.DestroyUi(p, UI_HUD);
            CuiHelper.AddUi(p, c);
        }

        private static CuiElement Texto(string texto, int tamano, string fuente, string color, TextAnchor alineacion)
        {
            return new CuiElement
            {
                Components =
                {
                    new CuiTextComponent { Text = texto, FontSize = tamano, Font = fuente, Color = color, Align = alineacion },
                    new CuiRectTransformComponent()
                }
            };
        }

        private static void Agregar(CuiElementContainer c, CuiElement el, string padre, string nombre,
                                    string aMin, string aMax, string oMin, string oMax)
        {
            el.Parent = padre;
            el.Name = nombre;
            var rt = el.Components.OfType<CuiRectTransformComponent>().FirstOrDefault();
            if (rt != null)
            {
                rt.AnchorMin = aMin;
                rt.AnchorMax = aMax;
                rt.OffsetMin = oMin;
                rt.OffsetMax = oMax;
            }
            c.Add(el);
        }

        private static void AgregarBoton(CuiElementContainer c, CuiElement el, string padre, string nombre, string oMin, string oMax)
        {
            el.Parent = padre;
            el.Name = nombre;
            var rt = el.Components.OfType<CuiRectTransformComponent>().FirstOrDefault();
            if (rt != null)
            {
                rt.AnchorMin = "0.5 0.5";
                rt.AnchorMax = "0.5 0.5";
                rt.OffsetMin = oMin;
                rt.OffsetMax = oMax;
            }
            c.Add(el);
        }

        [ChatCommand("barco")]
        private void CmdBarco(BasePlayer p, string cmd, string[] args)
        {
            if (p == null) return;

            Tugboat tug;
            if (!_barcoDelJugador.TryGetValue(p, out tug) || tug == null || tug.IsDestroyed)
            {
                var asiento = p.GetMounted() as BaseMountable;
                tug = asiento?.GetParentEntity() as Tugboat;
            }

            if (tug == null)
            {
                PrintToChat(p, T(p, "NecesitasBarco"));
                return;
            }

            _barcoDelJugador[p] = tug;

            // /barco abre el panel. /barco chat sigue disponible como respaldo (si el CUI falla).
            if (args != null && args.Length > 0 && args[0].ToLowerInvariant() == "chat")
            {
                MostrarResumen(p, tug);
                return;
            }

            DibujarGestion(p, tug);
        }

        /// <summary>Estado del barco por chat: sin UI dibujada, no depende del cliente.</summary>
        private void MostrarResumen(BasePlayer p, Tugboat tug)
        {
            var fs = tug.GetFuelSystem();
            int actual = fs != null ? fs.GetFuelAmount() : 0;
            int capacidad = fs != null ? fs.GetFuelCapacity() : 0;

            var b = DuenoDe(tug);
            string dueno = b == null
                ? T(p, "SinDueno")
                : (BasePlayer.FindByID(b.Dueno)?.displayName ?? b.Dueno.ToString());

            bool mantenido = TieneMantenimiento(tug);
            float vida = tug.MaxHealth() > 0f ? (tug.health / tug.MaxHealth()) * 100f : 0f;

            string resumenCaja = "";
            var req = _config.Mantenimiento.MaterialesPorIntervalo;
            if (req != null)
                resumenCaja = string.Join(", ", req.Select(mm => mm.Shortname + " " + StockDe(tug, mm.Shortname)).ToArray());

            PrintToChat(p, T(p, "Gestion"));
            PrintToChat(p, T(p, "GestionDueno", dueno));
            PrintToChat(p, T(p, "GestionCombustible", actual, capacidad));
            PrintToChat(p, T(p, "GestionEstado",
                        T(p, tug.EngineOn() ? "Encendido" : "Apagado"),
                        T(p, tug.LightsAreOn ? "On" : "Off"),
                        vida.ToString("0")));
            PrintToChat(p, mantenido
                ? T(p, "GestionMantSi", resumenCaja, IntervalosRestantes(tug))
                : T(p, "GestionMantNo", _config.Mantenimiento.DanioPorIntervalo.ToString("0"), _config.Mantenimiento.IntervaloSegundos));
            PrintToChat(p, T(p, "InfoComandos"));
        }

        [ChatCommand("motor")]
        private void CmdMotorChat(BasePlayer p, string cmd, string[] args)
        {
            if (p == null) return;

            var tug = BarcoQueManeja(p);
            Tugboat guardado;
            if (tug == null && _barcoDelJugador.TryGetValue(p, out guardado) && guardado != null && !guardado.IsDestroyed)
                tug = guardado;

            if (tug == null) { PrintToChat(p, T(p, "NecesitasBarco")); return; }

            AlternarMotor(p, tug);
            PrintToChat(p, T(p, "HudMotor", T(p, tug.EngineOn() ? "Encendido" : "Apagado")));
        }

        [ChatCommand("luces")]
        private void CmdLucesChat(BasePlayer p, string cmd, string[] args)
        {
            if (p == null) return;

            var tug = BarcoQueManeja(p);
            Tugboat guardado;
            if (tug == null && _barcoDelJugador.TryGetValue(p, out guardado) && guardado != null && !guardado.IsDestroyed)
                tug = guardado;

            if (tug == null) { PrintToChat(p, T(p, "NecesitasBarco")); return; }

            AlternarLuces(p, tug);
        }

        [ChatCommand("caja")]
        private void CmdCajaChat(BasePlayer p, string cmd, string[] args)
        {
            if (p == null) return;

            var tug = BarcoQueManeja(p);
            if (tug == null)
            {
                Tugboat guardado;
                if (_barcoDelJugador.TryGetValue(p, out guardado) && guardado != null && !guardado.IsDestroyed)
                    tug = guardado;
            }

            if (tug == null) { PrintToChat(p, T(p, "NecesitasBarco")); return; }

            _barcoDelJugador[p] = tug;
            CuiHelper.DestroyUi(p, UI_GESTION);
            AbrirCaja(p, tug);
        }

        private void DibujarGestion(BasePlayer p, Tugboat tug)
        {
            var fs = tug.GetFuelSystem();
            int actual = fs != null ? fs.GetFuelAmount() : 0;
            int capacidad = fs != null ? fs.GetFuelCapacity() : 0;

            var b = DuenoDe(tug);
            string dueno = b == null
                ? T(p, "SinDueno")
                : (BasePlayer.FindByID(b.Dueno)?.displayName ?? b.Dueno.ToString());

            bool mantenido = TieneMantenimiento(tug);
            float vidaPct = tug.MaxHealth() > 0f ? (tug.health / tug.MaxHealth()) * 100f : 0f;

            var c = new CuiElementContainer();
            c.Add(new CuiPanel
            {
                CursorEnabled = true,
                Image = { Color = "0.1 0.105 0.11 0.92" },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-180 -150", OffsetMax = "180 150" }
            }, "Overlay", UI_GESTION);

            Agregar(c, Texto(T(p, "Gestion"), 14, "robotocondensed-bold.ttf", "0.86 0.83 0.76 1", TextAnchor.MiddleCenter), UI_GESTION, "bt_g1",
                  "0.5 0.5", "0.5 0.5", "-170 122", "170 146");

            Agregar(c, Texto(T(p, "GestionDueno", dueno), 11, "robotocondensed-regular.ttf", "0.78 0.77 0.74 1", TextAnchor.MiddleLeft), UI_GESTION, "bt_g8",
                  "0.5 0.5", "0.5 0.5", "-160 98", "160 118");

            Agregar(c, Texto(T(p, "GestionCombustible", actual, capacidad), 11, "robotocondensed-regular.ttf", "0.78 0.77 0.74 1", TextAnchor.MiddleLeft), UI_GESTION, "bt_g2",
                  "0.5 0.5", "0.5 0.5", "-160 74", "160 94");

            Agregar(c, Texto(T(p, "GestionEstado",
                        T(p, tug.EngineOn() ? "Encendido" : "Apagado"),
                        T(p, tug.LightsAreOn ? "On" : "Off"),
                        vidaPct.ToString("0")), 11, "robotocondensed-regular.ttf", "0.78 0.77 0.74 1", TextAnchor.MiddleLeft), UI_GESTION, "bt_g3",
                  "0.5 0.5", "0.5 0.5", "-160 50", "160 70");

            string resumenCaja = _config.Mantenimiento.MaterialesPorIntervalo == null
                ? ""
                : string.Join(", ", _config.Mantenimiento.MaterialesPorIntervalo
                    .Select(mm => $"{mm.Shortname} {StockDe(tug, mm.Shortname)}").ToArray());

            Agregar(c, Texto(mantenido
                      ? T(p, "GestionMantSi", resumenCaja, IntervalosRestantes(tug))
                      : T(p, "GestionMantNo", _config.Mantenimiento.DanioPorIntervalo.ToString("0"), _config.Mantenimiento.IntervaloSegundos),
                      10, "robotocondensed-regular.ttf",
                      mantenido ? "0.6 0.8 0.55 1" : "0.9 0.45 0.35 1",
                      TextAnchor.MiddleLeft), UI_GESTION, "bt_g9",
                  "0.5 0.5", "0.5 0.5", "-160 26", "160 46");

            AgregarBoton(c, UI_GESTION, "bt_g4", T(p, "BotonMotor", T(p, tug.EngineOn() ? "Off" : "On")),
                  "bt.motor", "0.38 0.45 0.21 1", "-160 -12", "-10 20");

            AgregarBoton(c, UI_GESTION, "bt_g5", T(p, "BotonLuces", T(p, tug.LightsAreOn ? "Off" : "On")),
                  "bt.luces", "0.25 0.35 0.45 1", "10 -12", "160 20");

            AgregarBoton(c, UI_GESTION, "bt_g10", T(p, "BotonCaja"),
                  "bt.caja", "0.22 0.38 0.22 1", "-160 -56", "160 -24");

            // (se quito el boton REFUEL: no lo queria el dueno y ensuciaba el panel)

            AgregarBoton(c, UI_GESTION, "bt_g7", T(p, "BotonCerrar"),
                  "bt.cerrar_gestion", "0.55 0.2 0.15 1", "10 -100", "160 -68");
            CuiHelper.DestroyUi(p, UI_GESTION);
            CuiHelper.AddUi(p, c);
        }

        private static void AgregarBoton(CuiElementContainer c, string padre, string nombre, string texto,
                                         string comando, string color, string oMin, string oMax)
        {
            // Igual que CuiElementContainer.Add(CuiButton): el boton y su texto van en
            // elementos separados, el texto cuelga del boton a pantalla completa.
            Agregar(c, new CuiElement
            {
                Components =
                {
                    new CuiButtonComponent { Color = color, Command = comando },
                    new CuiRectTransformComponent()
                }
            }, padre, nombre, "0.5 0.5", "0.5 0.5", oMin, oMax);

            Agregar(c, Texto(texto, 11, "robotocondensed-bold.ttf", "0.95 0.94 0.9 1", TextAnchor.MiddleCenter),
                    nombre, nombre + "_t", "0 0", "1 1", "0 0", "0 0");
        }

        private void AlternarMotor(BasePlayer p, Tugboat tug)
        {
            if (p == null || tug == null) return;

            bool encender = !tug.EngineOn();

            if (encender)
            {
                var fs = tug.GetFuelSystem();
                // GetFuelAmount() es directo; HasFuel() usa un cache de 1-2 s y da falsos negativos.
                if (fs == null || fs.GetFuelAmount() <= 0)
                {
                    PrintToChat(p, T(p, "SinCombustible"));
                    return;
                }

                // El juego solo mantiene el motor encendido con conductor reciente:
                // MotorRowboat.EngineOnEligible() exige TimeSinceDriver() < 75s.
                if (!tug.IsDriver(p))
                {
                    PrintToChat(p, T(p, "MotorDesdeTimon"));
                    return;
                }
            }

            tug.EngineToggle(encender);
        }

        private void AlternarLuces(BasePlayer p, Tugboat tug)
        {
            if (p == null || tug == null) return;
            tug.LightToggle(p);
        }

        /// <summary>Jugador del comando. Los botones CUI pueden llegar sin Player() pero con conexion.</summary>
        private static BasePlayer JugadorDe(ConsoleSystem.Arg arg)
        {
            if (arg == null) return null;
            var p = arg.Player();
            if (p != null) return p;
            return arg.Connection?.player as BasePlayer;
        }

        [ConsoleCommand("bt.motor")]
        private void CmdMotor(ConsoleSystem.Arg arg)
        {
            var p = JugadorDe(arg);
            if (p == null) return;

            Tugboat tug;
            if (!_barcoDelJugador.TryGetValue(p, out tug) || tug == null || tug.IsDestroyed) return;

            AlternarMotor(p, tug);
            DibujarGestion(p, tug);
        }

        [ConsoleCommand("bt.luces")]
        private void CmdLuces(ConsoleSystem.Arg arg)
        {
            var p = JugadorDe(arg);
            if (p == null) return;

            Tugboat tug;
            if (!_barcoDelJugador.TryGetValue(p, out tug) || tug == null || tug.IsDestroyed) return;

            AlternarLuces(p, tug);
            DibujarGestion(p, tug);
        }

        [ConsoleCommand("bt.recargar")]
        private void CmdRecargar(ConsoleSystem.Arg arg)
        {
            var p = JugadorDe(arg);
            if (p == null || !EsAdmin(p)) return;

            Tugboat tug;
            if (!_barcoDelJugador.TryGetValue(p, out tug) || tug == null || tug.IsDestroyed) return;

            var fs = tug.GetFuelSystem();
            if (fs == null) return;

            int faltan = fs.GetFuelCapacity() - fs.GetFuelAmount();
            if (faltan > 0) fs.AddFuel(faltan);

            PrintToChat(p, T(p, "TanqueLleno", fs.GetFuelAmount(), fs.GetFuelCapacity()));
            DibujarGestion(p, tug);
        }

        [ConsoleCommand("bt.cerrar_gestion")]
        private void CmdCerrarGestion(ConsoleSystem.Arg arg)
        {
            var p = JugadorDe(arg);
            if (p != null) CuiHelper.DestroyUi(p, UI_GESTION);
        }
        #endregion

        #region Caja de mantenimiento (storage nativo del barco)
        // El barco YA SABE guardar y restaurar una caja: MotorRowboat (clase base del Tugboat)
        // tiene `EntityRef<StorageContainer> storageUnitInstance` y en Save/Load escribe/lee
        // `info.msg.motorBoat.storageid`. OnChildAdded vincula el hijo cuyo prefabID coincide con
        // `storageUnitPrefab`. El Tugboat solo no la trae porque su prefab no la define.
        //
        // Por eso la caja es PERSISTENTE y real: se crea una vez, se cuelga del barco con
        // enableSaving = true y se vincula con storageUnitInstance.Set(). Rust la guarda como
        // entidad hija y el uid queda en el protobuf del barco. No hay UI propia ni copia en
        // memoria: el inventario del contenedor ES la caja.
        // Un Tool Cupboard es StorageContainer + IPrivilege: hereda el guardado y ademas da
        // privilegios, que es lo que hacia falta para poder ponerle un candado.
        private const string PREFAB_CAJA = "assets/prefabs/deployable/tool cupboard/cupboard.tool.deployed.prefab";

        /// <summary>Posicion de la caja dentro del barco (local al casco). Se ajusta con bt.caja_pos.</summary>
        private static Vector3 PosicionCaja = new Vector3(0f, 5.6f, 0.5f);



        private bool EsCajaVisible(StorageContainer c)
            => c != null && !string.IsNullOrEmpty(c.PrefabName)
               && c.PrefabName.IndexOf("cupboard.tool.deployed", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>El contenedor que el barco tiene vinculado como su storage, o un hijo que sirva.</summary>
        private StorageContainer CajaDeBarco(Tugboat tug)
        {
            if (tug == null || tug.IsDestroyed) return null;

            var vinculada = tug.storageUnitInstance.Get(true);
            if (vinculada != null && !vinculada.IsDestroyed && !EsTanqueDeCombustible(vinculada))
                return vinculada;

            return null;
        }

        /// <summary>Crea la caja la primera vez y la deja vinculada al barco. Idempotente.</summary>
        // ---------------------------------------------------------------------------------
        // El TC del barco se autodestruia al pasar cerca de una base:
        //   BuildingPrivlidge.DecayTick -> EnsurePrimary()
        //   si hay OTRO TC dominante en el building, hace Kill(DestroyMode.Gib).
        // Como el barco entra en el building de la base del jugador, el TC de la base domina
        // y el del barco se elimina. DecayTick empieza con "if (decay == null) return",
        // asi que dejando decay en null nunca llega a EnsurePrimary.
        // ---------------------------------------------------------------------------------
        private static readonly FieldInfo _campoDecay =
            typeof(DecayEntity).GetField("decay", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);

        private void NeutralizarDecay(StorageContainer caja)
        {
            if (caja == null || caja.IsDestroyed) return;
            try
            {
                if (_campoDecay != null) _campoDecay.SetValue(caja, null);
                BuildingManager.server.StopDecayTick(caja);
            }
            catch (Exception e)
            {
                PrintWarning("NeutralizarDecay: " + e.Message);
            }
        }

        /// <summary>Deja la caja lista para usarse: panel, fisica y filtro. Idempotente.</summary>
        private void PrepararCaja(StorageContainer caja)
        {
            if (caja == null || caja.IsDestroyed) return;

            var tc = caja as BuildingPrivlidge;
            if (tc != null)
            {
                // El TC da privilegios y guarda igual, pero su panel nativo muestra "tu base no
                // esta protegida y esta decayendo": el juego calcula el upkeep de los BLOQUES y
                // un barco no tiene. Con el panel de caja generico ese cartel no aparece.
                caja.panelName = "generic_resizable";

                // Autorizar al dueno del barco, si no no puede abrirlo ni construir.
                if (caja.OwnerID != 0) tc.authorizedPlayers.Add(caja.OwnerID);
                // se le dejan los colliders: con ellos funciona el martillo y el E

                // sin esto se autodestruye al pasar cerca de una base con TC dominante
                NeutralizarDecay(caja);
            }
            else
            {
                caja.panelName = "generic_resizable";
                foreach (var col in caja.GetComponentsInChildren<Collider>(true))
                    if (col != null) col.enabled = false;
            }

            // Cuelga de un barco, no de un piso: sin esto el juego lo mata al navegar
            // (GroundWatch detecta y llama DestroyOnGroundMissing.OnGroundMissing -> Die).
            // OJO: Object.Destroy es diferido y en este server no se aplica; va DestroyImmediate.
            foreach (var mb in caja.GetComponentsInChildren<MonoBehaviour>(true).ToList())
            {
                if (mb == null) continue;
                var nombre = mb.GetType().Name;
                if (nombre.IndexOf("GroundMissing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    nombre.IndexOf("GroundWatch", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    UnityEngine.Object.DestroyImmediate(mb);
                }
            }

            EnlazarFiltro(caja);
        }

        /// <summary>Aplica la posicion configurada a las cajas que ya existen (al recargar el plugin).</summary>
        private void ReposicionarCajas()
        {
            foreach (var ent in BaseNetworkable.serverEntities.OfType<Tugboat>().ToList())
            {
                var c = CajaDeBarco(ent);
                if (c == null || c.IsDestroyed) continue;
                c.transform.localPosition = PosicionCaja;
                c.transform.localRotation = Quaternion.identity;
                c.SendNetworkUpdate();
            }
        }

        private StorageContainer AsegurarCaja(Tugboat tug)
        {
            if (tug == null || tug.IsDestroyed) return null;

            var existente = CajaDeBarco(tug);
            if (existente != null && EsCajaVisible(existente))
            {
                PrepararCaja(existente);   // re-preparar: el filtro pudo quedar del plugin viejo
                return existente;
            }

            // hay que crearla, o reemplazar un storage de otro prefab (el rowboat invisible)
            var caja = GameManager.server.CreateEntity(PREFAB_CAJA) as StorageContainer;
            if (caja == null)
            {
                PrintWarning("AsegurarCaja: no se pudo crear " + PREFAB_CAJA);
                return null;
            }

            caja.enableSaving = true;          // el juego la guarda como entidad hija del barco
            caja.OwnerID = tug.OwnerID;
            caja.Spawn();

            caja.SetParent(tug, null, false);
            caja.transform.localPosition = PosicionCaja;
            caja.transform.localRotation = Quaternion.identity;

            if (caja.inventory == null)
            {
                PrintWarning("AsegurarCaja: la caja no trajo inventario");
                MatarCaja(caja);
                return null;
            }

            // vincular: esto hace que Save escriba storageid y Load lo restaure
            tug.storageUnitInstance.Set(caja);

            // panel, sin colliders, filtro de deposito
            PrepararCaja(caja);


            // traspasar lo que hubiera en el contenedor anterior (el storage invisible del rowboat)
            if (existente != null && existente.inventory != null)
            {
                foreach (var it in existente.inventory.itemList.ToList())
                {
                    if (it == null) continue;
                    if (!it.MoveToContainer(caja.inventory)) it.Remove();
                }
                PrintWarning($"AsegurarCaja: caja {existente.net.ID.Value} ({existente.PrefabName}) reemplazada por {caja.net.ID.Value}");
                MatarCaja(existente);
            }

            // migrar lo que el barco tuviera guardado en el diccionario viejo
            var b = DuenoDe(tug);
            if (b != null && b.Caja != null && b.Caja.Count > 0 && caja.inventory.itemList.Count == 0)
            {
                foreach (var par in b.Stock().ToList())
                {
                    if (par.Value <= 0) continue;
                    var def = ItemManager.FindItemDefinition(par.Key);
                    if (def == null) continue;
                    var it = ItemManager.Create(def, par.Value, 0UL);
                    if (it != null && !it.MoveToContainer(caja.inventory)) it.Remove();
                }
                b.Stock().Clear();
                Data.Guardar(Name);
            }

            caja.SendNetworkUpdate();
            Puts($"Caja creada para el barco {tug.net.ID.Value} (net {caja.net.ID.Value}, {caja.inventory.capacity} slots, pos {PosicionCaja}).");
            return caja;
        }
        /// <summary>Solo entran los materiales que el mantenimiento consume.</summary>
        private bool EsMaterialDeMantenimiento(Item item)
        {
            if (item?.info == null) return false;

            var req = _config.Mantenimiento.MaterialesPorIntervalo;
            if (req == null) return false;

            foreach (var m in req)
                if (m.Shortname == item.info.shortname) return true;

            return false;
        }

        /// <summary>Filtro de deposito real. Carbon no implementa el hook OnItemFilter
        /// (verificado en Carbon.Common: solo existe CanAcceptItem), asi que el filtro se
        /// cablea en el delegado del contenedor. StorageContainer.CreateInventory asigna
        /// `_inventory.canAcceptItem = ItemFilter`: lo respetamos y agregamos el nuestro.</summary>
        private bool FiltroMantenimiento(BasePlayer player, Item item, StorageContainer caja)
        {
            if (caja == null || item?.info == null) return false;
            if (!EsMaterialDeMantenimiento(item)) return false;

            int cap = _config.Mantenimiento.CapacidadCajaPorMaterial;
            if (cap <= 0) return true;

            int hay = 0;
            foreach (var it in caja.inventory.itemList)
            {
                if (it == null || it.info == null) continue;
                if (it.info.shortname != item.info.shortname) continue;
                if (it == item) continue;          // el mismo item no se cuenta dos veces
                hay += it.amount;
            }

            return hay + item.amount <= cap;
        }

        private void EnlazarFiltro(StorageContainer caja)
        {
            if (caja?.inventory == null) return;

            // resetear al filtro nativo del juego: si el plugin se recargo, el delegado
            // anterior apuntaba al plugin viejo. StorageContainer.ItemFilter es publico.
            caja.inventory.canAcceptItem = caja.ItemFilter;
            var nativo = caja.inventory.canAcceptItem;

            caja.inventory.canAcceptItem = (player, item, slot) =>
            {
                if (nativo != null && !nativo(player, item, slot)) return false;
                return FiltroMantenimiento(player, item, caja);
            };
        }

        /// <summary>Hook de respaldo (Carbon si, Oxide tambien): mismo filtro a nivel contenedor.</summary>
        private object CanAcceptItem(ItemContainer container, Item item, int targetPos, BasePlayer player)
        {
            if (container == null || item == null) return null;
            if (container.entityOwner == null) return null;

            var caja = container.entityOwner as StorageContainer;
            if (caja == null || !EsCajaDeBarco(caja)) return null;

            return FiltroMantenimiento(player, item, caja) ? (object)null : false;
        }

        /// <summary>Evita que otro jugador abra la caja del barco.</summary>
        private object CanLootEntity(BasePlayer p, StorageContainer caja)
        {
            if (caja == null || !EsCajaDeBarco(caja)) return null;

            var tug = BarcoDeCaja(caja);
            if (tug == null) return null;

            return PuedeAcceder(p, tug) ? null : (object)false;
        }

        private bool EsCajaDeBarco(StorageContainer caja)
        {
            if (caja == null || caja.IsDestroyed || EsTanqueDeCombustible(caja)) return false;
            return BarcoDeCaja(caja) != null;
        }

        private void AbrirCaja(BasePlayer p, Tugboat tug)
        {
            if (p == null || tug == null) return;

            var b = DuenoDe(tug);
            if (b == null) { PrintToChat(p, T(p, "NecesitasBarco")); return; }

            if (!PuedeAcceder(p, tug))
            {
                PrintToChat(p, T(p, "NoEsTuyo"));
                return;
            }

            var caja = AsegurarCaja(tug);
            if (caja == null || caja.inventory == null)
            {
                PrintToChat(p, "No se pudo abrir la caja (ver consola del server).");
                return;
            }

            // re-chequear acceso: si la caja era de otro barco, cortar
            var delBarco = BarcoDeCaja(caja);
            if (delBarco != null && delBarco != tug && !PuedeAcceder(p, delBarco))
            {
                PrintToChat(p, T(p, "NoEsTuyo"));
                return;
            }

            p.inventory.loot.Clear();
            p.inventory.loot.StartLootingEntity(caja, false);
            p.inventory.loot.AddContainer(caja.inventory);
            p.inventory.loot.SendImmediate();
            p.ClientRPC(RpcTarget.Player("RPC_OpenLootPanel", p), caja.panelName);

            int porIntervalo = 0;
            var req = _config.Mantenimiento.MaterialesPorIntervalo;
            if (req != null && req.Count > 0) porIntervalo = req[0].Cantidad;
            PrintToChat(p, T(p, "CajaAyuda", porIntervalo, _config.Mantenimiento.IntervaloSegundos));
        }

        /// <summary>Cierra el loot del jugador. La caja NO se destruye: es parte del barco.</summary>
        private void CerrarCaja(ulong jugador)
        {
            var p = BasePlayer.FindByID(jugador);
            if (p == null) return;
            if (p.inventory.loot.IsLooting()) p.inventory.loot.Clear();
        }

        private void CerrarCaja(BasePlayer p)
        {
            if (p != null) CerrarCaja(p.userID);
        }

        /// <summary>Verificacion: el juego avisa cuando guarda una entidad. Sirve para probar
        /// que la caja del barco entra al save (no para modificarlo).</summary>
        private void OnEntitySaved(BaseNetworkable entity, BaseNetworkable.SaveInfo info)
        {
            var caja = entity as StorageContainer;
            if (caja == null || caja.IsDestroyed) return;
            if (EsTanqueDeCombustible(caja)) return;

            var tug = BarcoDeCaja(caja);
            if (tug == null) return;

            PrintWarning($"bt.save: caja net {caja.net.ID.Value} guardada con el barco net {tug.net.ID.Value} " +
                         $"items {caja.inventory?.itemList.Count ?? 0} parent {(caja.GetParentEntity() != null ? "si" : "NO")}");
        }

        /// <summary>Mueve la caja del barco en caliente: bt.caja_pos [x] [y] [z]
        /// Sin argumentos muestra la posicion actual. Guarda la elegida para las proximas.</summary>
        /// <summary>Compara TODOS los armarios del server: el de la base contra el del barco.
        /// Muestra upkeep, protectedMinutes y si tienen building asociado.
        /// Uso: bt.tc_diag</summary>
        [ConsoleCommand("bt.tc_diag")]
        private void CmdTcDiag(ConsoleSystem.Arg arg)
        {
            var tcs = UnityEngine.Object.FindObjectsOfType<BuildingPrivlidge>();
            PrintWarning($"=== bt.tc_diag: {tcs.Length} armario(s) ===");

            foreach (var tc in tcs)
            {
                if (tc == null || tc.IsDestroyed) continue;

                var padre = tc.GetParentEntity();
                var building = tc.GetBuilding();
                var costo = Facepunch.Pool.Get<List<ItemAmount>>();
                tc.CalculateUpkeepCostAmounts(costo);

                string listaCosto = costo.Count == 0
                    ? "(vacio)"
                    : string.Join(", ", costo.Select(x => x.itemDef.shortname + " " + x.amount.ToString("0.#")).ToArray());
                Facepunch.Pool.FreeUnmanaged(ref costo);

                var dentro = tc.inventory != null
                    ? string.Join(", ", tc.inventory.itemList.Where(i => i != null && i.info != null)
                        .GroupBy(i => i.info.shortname).Select(g => g.Key + ":" + g.Sum(i => i.amount)).ToArray())
                    : "sin inventario";

                PrintWarning($"  TC net {tc.net.ID.Value} pos {tc.transform.position} " +
                             $"parent {(padre != null ? padre.ShortPrefabName + " " + padre.net.ID.Value : "null")}");
                PrintWarning($"    building {(building != null ? "si" : "NULL")} " +
                             $"decayEntities {(building != null ? building.decayEntities.Count : -1)} " +
                             $"protectedMinutes {tc.GetProtectedMinutes(true):0} " +
                             $"upkeepPeriod {tc.CalculateUpkeepPeriodMinutes():0} min");
                PrintWarning($"    costoUpkeep [{listaCosto}]");
                PrintWarning($"    autorizados {tc.authorizedPlayers.Count} inventario [{dentro}]");
                PrintWarning($"    esCajaDeBarco {EsCajaDeBarco(tc)}");
            }
        }

        /// <summary>Lista los items que el juego considera combustible (categoria Fuel).
        /// Uso: bt.fuels</summary>
        [ConsoleCommand("bt.fuels")]
        private void CmdFuels(ConsoleSystem.Arg arg)
        {
            var lista = ItemManager.itemList
                .Where(d => d != null && d.shortname != null &&
                            (d.shortname.Contains("fuel") || d.shortname.Contains("diesel") ||
                             d.shortname.Contains("oil") || d.shortname.Contains("crude")))
                .Select(d => d.shortname + " (" + d.displayName.english + ") cat " + d.category + " stack " + d.stackable)
                .ToArray();

            PrintWarning($"=== posibles combustibles: {lista.Length} ===");
            foreach (var l in lista) PrintWarning("  " + l);
        }

        /// <summary>Prueba de mantenimiento: bt.danio &lt;netid&gt; &lt;hp&gt; baja la vida del barco
        /// para comprobar que el armario lo repara solo.</summary>
        [ConsoleCommand("bt.danio")]
        private void CmdDanio(ConsoleSystem.Arg arg)
        {
            ulong id;
            if (!ulong.TryParse(arg.GetString(0, "0"), out id))
            {
                PrintWarning("bt.danio <netid> <hp>");
                return;
            }

            float hp = arg.GetFloat(1, 500f);
            var tug = BaseNetworkable.serverEntities.OfType<Tugboat>().FirstOrDefault(x => x != null && x.net.ID.Value == id);
            if (tug == null) { PrintWarning($"bt.danio: no encontre el barco {id}"); return; }

            float antes = tug.health;
            tug.health = Math.Max(1f, tug.health - hp);
            PrintWarning($"bt.danio: barco {id} {antes:0} -> {tug.health:0}. " +
                         $"Materiales [{StockTextoDe(tug, DuenoDe(tug))}] " +
                         $"repara {(TieneMantenimiento(tug) ? "SI" : "NO")} " +
                         $"(~{_config.Mantenimiento.MinutosReparacionCompleta:0} min al 100%)");
        }

        /// <summary>Diagnostico de idioma: bt.idioma</summary>
        [ConsoleCommand("bt.idioma")]
        private void CmdIdioma(ConsoleSystem.Arg arg)
        {
            PrintWarning($"config.Idioma = '{_config.Idioma}'");
            PrintWarning($"default de Oxide = '{lang.GetLanguage(null)}'");

            foreach (var pl in BasePlayer.activePlayerList)
            {
                if (pl == null) continue;
                PrintWarning($"  {pl.displayName}: idioma '{lang.GetLanguage(pl.UserIDString)}' " +
                             $"Construir='{T(pl, "Construir")}' MatNecesarios='{T(pl, "MatNecesarios")}'");
            }
        }

        /// <summary>Autodiagnostico de compatibilidad: bt.check
        /// Verifica que existan las APIs internas del juego que usa el plugin.
        /// Sirve para saber si va a funcionar en un server con otra version.</summary>
        [ConsoleCommand("bt.check")]
        private void CmdCheck(ConsoleSystem.Arg arg)
        {
            int ok = 0, faltan = 0;

            void Ver(string nombre, bool existe, string detalle = null)
            {
                if (existe) { ok++; PrintWarning($"  OK    {nombre}{(detalle != null ? "  (" + detalle + ")" : "")}"); }
                else { faltan++; PrintWarning($"  FALTA {nombre}  <-- el plugin puede fallar"); }
            }

            PrintWarning($"=== bt.check: BuyableTugboats en {UnityEngine.Application.unityVersion} ===");

            // armario: vinculo nativo del barco
            Ver("Tugboat.storageUnitInstance",
                typeof(MotorRowboat).GetField("storageUnitInstance", BindingFlags.Public | BindingFlags.Instance) != null);
            Ver("Tugboat.fuelPerSec",
                typeof(MotorRowboat).GetField("fuelPerSec", BindingFlags.Public | BindingFlags.Instance) != null);
            Ver("StorageContainer.allowedItems",
                typeof(StorageContainer).GetField("allowedItems", BindingFlags.Public | BindingFlags.Instance) != null);
            Ver("StorageContainer.ItemFilter",
                typeof(StorageContainer).GetMethods().Any(m => m.Name == "ItemFilter"));
            Ver("ItemContainer.SetOnlyAllowedItems",
                typeof(ItemContainer).GetMethods().Any(m => m.Name == "SetOnlyAllowedItems"));
            Ver("BuildingPrivlidge", typeof(BuildingPrivlidge) != null);

            // el que se rompe en silencio si lo renombran
            var campoDecay = typeof(DecayEntity).GetField("decay", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);
            Ver("DecayEntity.decay (privado, por reflexion)", campoDecay != null,
                campoDecay != null ? "protege el armario de la autodestruccion" : "el armario puede desaparecer");

            Ver("BuildingManager.server",
                typeof(BuildingManager).GetMembers(BindingFlags.Public | BindingFlags.Static).Any(m => m.Name == "server"));

            // componentes que se borran por nombre de tipo
            Ver("DestroyOnGroundMissing", typeof(DestroyOnGroundMissing) != null);

            // NPC y conversacion
            Ver("NPCTalking", typeof(NPCTalking) != null);
            Ver("ConversationData.AbstractSpeechNodeData", typeof(ConversationData.AbstractSpeechNodeData) != null);

            // combustibles
            foreach (var c in COMBUSTIBLES_VALIDOS)
                Ver($"item '{c}'", ItemManager.FindItemDefinition(c) != null);

            // prefabs
            var prefabCaja = GameManager.server?.FindPrefab(PREFAB_CAJA);
            Ver($"prefab '{PREFAB_CAJA}'", prefabCaja != null);
            var prefabBarco = GameManager.server?.FindPrefab(PREFAB_TUGBOAT);
            Ver($"prefab '{PREFAB_TUGBOAT}'", prefabBarco != null);

            PrintWarning($"=== bt.check: {ok} OK, {faltan} faltantes ===");
            if (faltan > 0)
                PrintWarning("Hay APIs que no existen en esta version del juego: revisar antes de usar en produccion.");
        }

        /// <summary>Lista los contenedores dropeados cerca de los barcos (para recuperar material).</summary>
        [ConsoleCommand("bt.drops")]
        private void CmdDrops(ConsoleSystem.Arg arg)
        {
            var drops = UnityEngine.Object.FindObjectsOfType<DroppedItemContainer>();
            PrintWarning($"=== bt.drops: {drops.Length} contenedor(es) dropeado(s) ===");
            foreach (var d in drops)
            {
                if (d == null || d.inventory == null) continue;
                var dentro = string.Join(", ", d.inventory.itemList.Where(i => i != null && i.info != null)
                    .GroupBy(i => i.info.shortname).Select(g => g.Key + ":" + g.Sum(i => i.amount)).ToArray());
                PrintWarning($"  net {d.net.ID.Value} pos {d.transform.position} [{dentro}]");
            }
        }

        /// <summary>Devuelve al armario lo que haya quedado dropeado cerca del barco.
        /// Uso: bt.recuperar [netid]</summary>
        [ConsoleCommand("bt.recuperar")]
        private void CmdRecuperar(ConsoleSystem.Arg arg)
        {
            string netid = arg.Args != null && arg.Args.Length > 0 ? arg.Args[0].ToString() : null;

            Tugboat tug = null;
            foreach (var t in UnityEngine.Object.FindObjectsOfType<Tugboat>())
                if (t != null && (netid == null || t.net.ID.Value.ToString() == netid)) { tug = t; break; }

            if (tug == null) { PrintWarning("bt.recuperar: no encontre el barco"); return; }

            var caja = AsegurarCaja(tug);
            if (caja?.inventory == null) { PrintWarning("bt.recuperar: el barco no tiene armario"); return; }

            int movidos = 0;
            foreach (var d in UnityEngine.Object.FindObjectsOfType<DroppedItemContainer>())
            {
                if (d == null || d.inventory == null) continue;
                if (Vector3.Distance(d.transform.position, tug.transform.position) > 15f) continue;

                foreach (var it in d.inventory.itemList.ToList())
                {
                    if (it == null) continue;
                    if (it.MoveToContainer(caja.inventory)) movidos++;
                }

                if (d.inventory.itemList.Count == 0) d.Kill();
            }

            PrintWarning($"bt.recuperar: {movidos} item(s) devueltos al armario del barco {tug.net.ID.Value} " +
                         $"[{StockTextoDe(tug, DuenoDe(tug))}]");
        }

        [ConsoleCommand("bt.caja_pos")]
        private void CmdCajaPos(ConsoleSystem.Arg arg)
        {
            var tugs = UnityEngine.Object.FindObjectsOfType<Tugboat>();
            if (tugs.Length == 0) { PrintWarning("bt.caja_pos: no hay barcos"); return; }

            var tug = tugs[0];
            var caja = AsegurarCaja(tug);
            if (caja == null) { PrintWarning("bt.caja_pos: el barco no tiene caja"); return; }

            if (arg.Args == null || arg.Args.Length < 3)
            {
                PrintWarning($"bt.caja_pos: actual {caja.transform.localPosition} (usa bt.caja_pos x y z)");
                return;
            }

            float x = arg.GetFloat(0, PosicionCaja.x);
            float y = arg.GetFloat(1, PosicionCaja.y);
            float z = arg.GetFloat(2, PosicionCaja.z);

            PosicionCaja = new Vector3(x, y, z);
            caja.transform.localPosition = PosicionCaja;
            caja.SendNetworkUpdate();

            // guardar en la config para que sobreviva recargas del plugin
            _config.Mantenimiento.CajaX = x;
            _config.Mantenimiento.CajaY = y;
            _config.Mantenimiento.CajaZ = z;
            SaveConfig();

            PrintWarning($"bt.caja_pos: movida a {PosicionCaja} (world {caja.transform.position}) y guardada en la config");
        }

        [ConsoleCommand("bt.caja")]
        private void CmdCaja(ConsoleSystem.Arg arg)
        {
            var p = arg.Player();
            if (p == null) return;

            var tug = BarcoQueManeja(p);
            if (tug == null)
            {
                PrintToChat(p, T(p, "NecesitasBarco"));
                return;
            }

            _barcoDelJugador[p] = tug;
            CuiHelper.DestroyUi(p, UI_GESTION);
            AbrirCaja(p, tug);
        }

        /// <summary>Red de seguridad: el armario del barco NO se puede destruir mientras el barco
        /// este vivo. BuildingPrivlidge.EnsurePrimary() lo mata con Kill() cuando el barco pasa
        /// cerca de una base con TC dominante; este hook cancela ese Kill.
        /// Se deja pasar cuando el barco muere (para no dejar la caja huerfana) o cuando el
        /// propio plugin la esta reemplazando.</summary>
        private static bool _permitirKillCaja = false;

        private object OnEntityKill(BaseNetworkable entity)
        {
            var caja = entity as StorageContainer;
            if (caja == null) return null;
            if (string.IsNullOrEmpty(caja.PrefabName)) return null;
            if (caja.PrefabName.IndexOf("cupboard", StringComparison.OrdinalIgnoreCase) < 0) return null;

            var padre = caja.GetParentEntity();

            // el barco se esta yendo: dejar que la caja lo siga
            var tug = padre as Tugboat;
            if (tug != null && (tug.IsDestroyed || tug.IsDying)) return null;
            if (_permitirKillCaja) return null;

            if (tug != null)
            {
                PrintWarning($"bt.kill BLOQUEADO: la caja {caja.net.ID.Value} del barco {tug.net.ID.Value} " +
                             $"iba a ser destruida en {caja.transform.position} (items {caja.inventory?.itemList.Count ?? -1}). No se permite.");
                return false;   // cancela el Kill
            }

            return null;
        }

        /// <summary>Destruye una caja a proposito (reemplazo por otro prefab).</summary>
        private static void MatarCaja(StorageContainer caja)
        {
            if (caja == null || caja.IsDestroyed) return;
            _permitirKillCaja = true;
            try { caja.Kill(); }
            finally { _permitirKillCaja = false; }
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            CerrarCaja(player);
        }
        #endregion

        #region Propiedad, PvE y mantenimiento
        private readonly Dictionary<ulong, Tugboat> _barcosVivos = new Dictionary<ulong, Tugboat>();

        private void RegistrarDueno(Tugboat tug, BasePlayer p)
        {
            if (tug == null || p == null) return;

            var id = tug.net.ID.Value;
            Data.Barcos[id] = new Barco { Dueno = p.userID, Equipo = p.currentTeam };
            _barcosVivos[id] = tug;

            // los tres plugins originales (TugMe, MyTugBoat, TugboatPirates) hacen esto:
            // el OwnerID del barco es el jugador, y el juego lo usa en decay, locks y loot.
            tug.OwnerID = p.userID;

            // el juego cancela el decay vanilla por nosotros: lo hace el propio
            // VehicleDecayProtection con tug.CancelInvoke(tug.BoatDecay)
            tug.CancelInvoke(new Action(tug.BoatDecay));

            // autorizacion propia del vehiculo (VehiclePrivilege, "TC del barco")
            var privilegio = PrivilegioDe(tug);
            if (privilegio != null && !privilegio.IsAuthed(p))
                privilegio.AddPlayer(p);

            // combustible configurable (tipo y consumo)
            AplicarCombustible(tug);

            // armario de mantenimiento desde el primer momento, no recien al abrir /caja
            AsegurarCaja(tug);

            Data.Guardar(Name);

            Puts($"Tugboat {id} registrado a {p.displayName} ({p.userID}); equipo {p.currentTeam}; privilegio: {(privilegio != null ? "sí" : "no")}.");
        }

        /// <summary>VehiclePrivilege es un hijo del prefab, como la caja.</summary>
        private static VehiclePrivilege PrivilegioDe(Tugboat tug)
        {
            if (tug == null) return null;
            foreach (var hijo in tug.children)
            {
                var priv = hijo as VehiclePrivilege;
                if (priv != null) return priv;
            }
            return null;
        }

        private Barco DuenoDe(Tugboat tug)
        {
            if (tug == null) return null;
            Barco b;
            return Data.Barcos.TryGetValue(tug.net.ID.Value, out b) ? b : null;
        }

        private static bool EsDuenoOEquipo(BasePlayer p, Barco b)
        {
            if (p == null || b == null) return false;
            if (b.Dueno == p.userID) return true;
            if (b.Equipo != 0 && p.currentTeam != 0 && p.currentTeam == b.Equipo) return true;
            return false;
        }

        private bool PuedeAcceder(BasePlayer p, Tugboat tug)
        {
            if (p == null) return false;
            if (EsAdmin(p)) return true;

            // si el barco trae VehiclePrivilege, manda el sistema del juego
            var privilegio = PrivilegioDe(tug);
            if (privilegio != null) return privilegio.IsAuthed(p);

            var b = DuenoDe(tug);
            if (b == null) return true;          // barco sin dueño (spawn natural)
            return EsDuenoOEquipo(p, b);
        }

        /// <summary>PvE: otro jugador no le hace daño al barco. El decay (sin atacante) pasa.</summary>
        private object OnEntityTakeDamage(BaseCombatEntity entidad, HitInfo info)
        {
            if (entidad == null || info == null) return null;

            var tug = entidad as Tugboat;
            if (tug == null) return null;
            if (_config.Mantenimiento.PermitirPvP) return null;

            var atacante = info.Initiator as BasePlayer;
            if (atacante == null) return null;   // decay, ambiente, caída
            if (PuedeAcceder(atacante, tug)) return null;

            return false;
        }

        /// <summary>El Tugboat NO trae caja de carga en el prefab: storageUnitPrefab es null
        /// y el unico StorageContainer hijo es el tanque de combustible. La caja de
        /// mantenimiento es el deployable que el jugador pone en la cubierta, que el barco
        /// adopta como hijo (Tugboat.SupportsChildDeployables / ForceDeployableSetParent).</summary>
        private static bool EsTanqueDeCombustible(StorageContainer caja)
            => caja != null && !string.IsNullOrEmpty(caja.PrefabName)
               && caja.PrefabName.IndexOf("fuel_storage", StringComparison.OrdinalIgnoreCase) >= 0;

        private static StorageContainer TanqueDeCombustible(Tugboat tug)
        {
            if (tug == null || tug.children == null) return null;

            foreach (var hijo in tug.children)
            {
                var c = hijo as StorageContainer;
                if (EsTanqueDeCombustible(c)) return c;
            }
            return null;
        }

        /// <summary>Los unicos combustibles validos del juego (verificado con bt.fuels).</summary>
        private static readonly string[] COMBUSTIBLES_VALIDOS = { "lowgradefuel", "crude.oil", "diesel_barrel" };

        /// <summary>Aplica lo configurado: que combustible acepta el tanque y cuanto consume.</summary>
        private void AplicarCombustible(Tugboat tug)
        {
            if (tug == null || tug.IsDestroyed) return;

            // consumo: fuelPerSec es publico en MotorRowboat
            if (_config.ConsumoPorSegundo >= 0f)
                tug.fuelPerSec = _config.ConsumoPorSegundo;

            // tipo: solo se aceptan los combustibles reales del juego
            string shortname = _config.TipoDeCombustible;
            if (string.IsNullOrEmpty(shortname)) shortname = "lowgradefuel";

            if (!COMBUSTIBLES_VALIDOS.Contains(shortname))
            {
                PrintWarning($"TipoDeCombustible '{shortname}' no existe. Validos: {string.Join(", ", COMBUSTIBLES_VALIDOS)}. Se usa lowgradefuel.");
                shortname = "lowgradefuel";
            }

            var def = ItemManager.FindItemDefinition(shortname);
            if (def == null) return;

            var tanque = TanqueDeCombustible(tug);
            if (tanque?.inventory == null) return;

            tanque.allowedItems = new[] { def };
            tanque.allowedItem = def;
            tanque.onlyAcceptCategory = ItemCategory.All;
            tanque.inventory.SetOnlyAllowedItems(new[] { def }, null, null);
        }

        private Tugboat BarcoDeCaja(StorageContainer caja)
        {
            if (caja == null) return null;

            // la caja cuelga del barco
            var padre = caja.GetParentEntity() as Tugboat;
            if (padre != null) return padre;

            foreach (var par in _barcosVivos)
            {
                var ent = par.Value;
                if (ent == null || ent.IsDestroyed) continue;
                if (ent.storageUnitInstance.Get(true) == caja) return ent;
            }
            return null;
        }

        private void IniciarMantenimiento()
        {
            if (!_config.Mantenimiento.Activo) return;

            // limpieza: los cimientos que se probaron para darle building al armario no
            // servian (un BuildingBlock en el agua no forma building) y quedaban invisibles
            // con collider, molestando al martillo. Se eliminan de todos los barcos.
            foreach (var ent in BaseNetworkable.serverEntities.OfType<Tugboat>().ToList())
            {
                if (ent == null || ent.IsDestroyed || ent.children == null) continue;
                foreach (var hijo in ent.children.ToList())
                {
                    var bb = hijo as BuildingBlock;
                    if (bb != null && !bb.IsDestroyed)
                    {
                        PrintWarning($"Cimiento huerfano eliminado del barco {ent.net.ID.Value}.");
                        bb.Kill(BaseNetworkable.DestroyMode.None);   // sin dropear el contenido
                    }
                }
            }

            // re-vincular barcos guardados que siguen existiendo
            foreach (var ent in BaseNetworkable.serverEntities.OfType<Tugboat>())
            {
                var id = ent.net.ID.Value;

                // si el data se perdio (migracion Carbon->Oxide, wipe de data, etc.) se
                // reconstruye desde el OwnerID del propio barco, que vive en el save del juego.
                if (!Data.Barcos.ContainsKey(id) && ent.OwnerID != 0 && ent.OwnerID.IsSteamId())
                {
                    Data.Barcos[id] = new Barco { Dueno = ent.OwnerID, Equipo = 0 };
                    PrintWarning($"Barco {id}: data perdido, reconstruido desde OwnerID {ent.OwnerID}.");
                }

                if (Data.Barcos.ContainsKey(id))
                {
                    _barcosVivos[id] = ent;
                    AplicarCombustible(ent);   // respeta tipo/consumo configurados tras un reinicio
                }
            }
            Data.Guardar(Name);

            // El tick corre seguido (60 s) solo para cortar el decay nativo y mirar el reloj;
            // el PAGO ocurre cada "IntervaloSegundos" (24 h por defecto), persistido por barco.
            int seg = Math.Max(30, _config.Mantenimiento.IntervaloSegundos);
            timer.Repeat(60f, 0, MantenimientoTick);
            timer.Repeat(5f, 0, ActualizarMantHud);

            var mat = _config.Mantenimiento.MaterialesPorIntervalo;
            string lista = mat == null || mat.Count == 0
                ? "sin materiales"
                : string.Join(" + ", mat.Select(m => m.Cantidad + " " + m.Shortname).ToArray());

            Puts($"Mantenimiento cada {seg / 3600f:0.#} h: {lista}. " +
                 $"Sin materiales: -{_config.Mantenimiento.DanioPorIntervalo} HP.");
        }

        private void MantenimientoTick()
        {
            if (!_config.Mantenimiento.Activo || _barcosVivos.Count == 0) return;

            long ahora = DateTime.UtcNow.Ticks;
            long periodo = TimeSpan.FromSeconds(Math.Max(30, _config.Mantenimiento.IntervaloSegundos)).Ticks;

            foreach (var par in _barcosVivos.ToList())
            {
                var tug = par.Value;

                if (tug == null || tug.IsDestroyed)
                {
                    _barcosVivos.Remove(par.Key);
                    Data.Barcos.Remove(par.Key);
                    continue;
                }

                // corta el decay nativo: el plugin decide cuando se rompe
                tug.CancelInvoke(new Action(tug.BoatDecay));
                tug.timeSinceLastUsedFuel = 0f;

                // El armario es parte del barco y no debe desaparecer:
                //  - si falta (murio por lo que sea) se vuelve a crear y se vincula
                //  - si esta dañado se repone a full
                var cajaViva = AsegurarCaja(tug);
                if (cajaViva != null && cajaViva.health < cajaViva.MaxHealth())
                    cajaViva.health = cajaViva.MaxHealth();

                // limpiar contenedores dropeados vacios que quedan colgando del barco
                if (tug.children != null)
                {
                    foreach (var hijo in tug.children.ToList())
                    {
                        var drop = hijo as DroppedItemContainer;
                        if (drop != null && drop.inventory != null && drop.inventory.itemList.Count == 0)
                            drop.Kill(BaseNetworkable.DestroyMode.None);
                    }
                }

                Barco b;
                if (!Data.Barcos.TryGetValue(par.Key, out b) || b == null) continue;

                // primer arranque: el reloj empieza ahora, no cobra de golpe
                if (b.UltimoPago == 0)
                {
                    b.UltimoPago = ahora;
                    Data.Guardar(Name);
                    continue;
                }

                // Reparacion y desgaste CONTINUOS: cada tick se aplica la parte proporcional
                // del intervalo, asi el barco se ve mantenerse (antes solo pasaba cada 24 h).
                double porcion = 60.0 / Math.Max(60, _config.Mantenimiento.IntervaloSegundos);

                if (TieneMantenimiento(tug))
                {
                    // reparacion visible: completa el barco en "MinutosReparacionCompleta"
                    float rep;
                    if (_config.Mantenimiento.MinutosReparacionCompleta > 0f)
                        rep = tug.MaxHealth() / _config.Mantenimiento.MinutosReparacionCompleta;   // HP por minuto (el tick es 1 min)
                    else
                        rep = (float)(_config.Mantenimiento.ReparacionPorIntervalo * porcion);

                    if (rep > 0f && tug.health < tug.MaxHealth())
                        tug.health = Math.Min(tug.MaxHealth(), tug.health + rep);
                }
                else
                {
                    // Daño desacoplado del cobro: si "HorasParaDestruirse" > 0, el barco se
                    // destruye en ese tiempo exacto desde vida llena, sin importar el intervalo.
                    float danio;
                    if (_config.Mantenimiento.HorasParaDestruirseSinMateriales > 0f)
                        danio = tug.MaxHealth() / (_config.Mantenimiento.HorasParaDestruirseSinMateriales * 60f);  // HP por minuto
                    else
                        danio = (float)(_config.Mantenimiento.DanioPorIntervalo * porcion);

                    if (danio > 0f) tug.Hurt(danio, DamageType.Decay, null, false);
                }

                // El cobro de materiales sigue siendo por periodo completo.
                if (ahora - b.UltimoPago < periodo) continue;

                if (TieneMantenimiento(tug))
                {
                    ConsumirMantenimiento(tug);
                    PrintWarning($"Barco {par.Key}: mantenimiento pagado, materiales consumidos.");
                }
                else
                {
                    PrintWarning($"Barco {par.Key}: sin materiales para el mantenimiento (no se cobro).");
                }

                b.UltimoPago = ahora;
                Data.Guardar(Name);
            }
        }

        /// <summary>Barco propio mas cercano al jugador (para mostrar el mantenimiento sin estar al timon).</summary>
        private Tugboat BarcoCerca(BasePlayer p)
        {
            if (p == null) return null;

            Tugboat mejor = null;
            float dist = 12f;

            foreach (var t in _barcosVivos.Values)
            {
                if (t == null || t.IsDestroyed) continue;
                float d = Vector3.Distance(p.transform.position, t.transform.position);
                if (d < dist) { dist = d; mejor = t; }
            }
            return mejor;
        }

        /// <summary>Refresca el cartel de mantenimiento de los jugadores cerca de su barco.</summary>
        private void ActualizarMantHud()
        {
            if (!_config.Mantenimiento.Activo)
            {
                foreach (var pl in BasePlayer.activePlayerList)
                    if (pl != null) CuiHelper.DestroyUi(pl, UI_MANT);
                return;
            }

            foreach (var p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsDestroyed) continue;

                Tugboat tug;
                if (!_barcoDelJugador.TryGetValue(p, out tug) || tug == null || tug.IsDestroyed)
                    tug = BarcoCerca(p);

                if (tug == null || !PuedeAcceder(p, tug))
                {
                    CuiHelper.DestroyUi(p, UI_MANT);
                    continue;
                }

                DibujarMantHud(p, tug);
            }
        }

        private void DibujarMantHud(BasePlayer p, Tugboat tug)
        {
            bool ok = TieneMantenimiento(tug);

            // Tiempo que ALCANZA el material que hay en el armario (no el proximo cobro).
            double minutos = IntervalosRestantes(tug) * (_config.Mantenimiento.IntervaloSegundos / 60.0);

            string tiempo;
            if (!ok)
                tiempo = _config.Idioma == "es" ? "SIN MATERIALES" : "NO MATERIALS";
            else if (minutos >= 1440)
                tiempo = $"{(int)(minutos / 1440)}d {(int)((minutos % 1440) / 60)}h";
            else if (minutos >= 60)
                tiempo = $"{(int)(minutos / 60)}h {(int)(minutos % 60)}m";
            else
                tiempo = $"{(int)minutos}m";

            string titulo = _config.Idioma == "es" ? "MANTENIMIENTO" : "UPKEEP";

            var c = new CuiElementContainer();
            c.Add(new CuiPanel
            {
                CursorEnabled = false,
                Image = { Color = "0.12 0.15 0.12 0.85" },
                RectTransform = { AnchorMin = "1 0", AnchorMax = "1 0", OffsetMin = "-268 150", OffsetMax = "-12 176" }
            }, "Overlay", UI_MANT);

            Agregar(c, Texto(titulo, 11, "robotocondensed-bold.ttf",
                      ok ? "0.62 0.85 0.55 1" : "0.92 0.5 0.38 1", TextAnchor.MiddleLeft),
                    UI_MANT, "bt_mt1", "0 0", "1 1", "8 0", "-90 0");

            Agregar(c, Texto(tiempo, 11, "robotocondensed-bold.ttf",
                      ok ? "0.62 0.85 0.55 1" : "0.92 0.5 0.38 1", TextAnchor.MiddleRight),
                    UI_MANT, "bt_mt2", "0 0", "1 1", "-120 0", "-8 0");

            CuiHelper.DestroyUi(p, UI_MANT);
            CuiHelper.AddUi(p, c);
        }

        /// <summary>Minutos que faltan para el proximo pago.</summary>
        private double MinutosParaPago(Tugboat tug)
        {
            if (tug == null || tug.net == null) return 0;

            Barco b;
            if (!Data.Barcos.TryGetValue(tug.net.ID.Value, out b) || b == null || b.UltimoPago == 0)
                return _config.Mantenimiento.IntervaloSegundos / 60.0;

            long periodo = TimeSpan.FromSeconds(Math.Max(30, _config.Mantenimiento.IntervaloSegundos)).Ticks;
            long restante = periodo - (DateTime.UtcNow.Ticks - b.UltimoPago);
            return restante <= 0 ? 0 : TimeSpan.FromTicks(restante).TotalMinutes;
        }
        private bool TieneMantenimiento(Tugboat tug)
        {
            var req = _config.Mantenimiento.MaterialesPorIntervalo;
            if (req == null || req.Count == 0) return false;

            foreach (var m in req)
                if (StockDe(tug, m.Shortname) < m.Cantidad) return false;

            return true;
        }

        private void ConsumirMantenimiento(Tugboat tug)
        {
            var req = _config.Mantenimiento.MaterialesPorIntervalo;
            if (req == null) return;

            // El stock vive en la caja real del barco: se consume de ahi.
            var caja = AsegurarCaja(tug);
            if (caja?.inventory == null) return;

            var inv = caja.inventory;

            foreach (var m in req)
            {
                int restante = m.Cantidad;

                foreach (var it in inv.itemList.ToList())
                {
                    if (restante <= 0) break;
                    if (it == null || it.info == null || it.info.shortname != m.Shortname) continue;

                    int sacar = Math.Min(it.amount, restante);
                    if (sacar >= it.amount) it.Remove();
                    else it.UseItem(sacar);
                    restante -= sacar;
                }
            }
        }

        /// <summary>Material disponible en el barco: la caja abierta manda sobre lo guardado.</summary>
        private int StockDe(Tugboat tug, string shortname)
        {
            var caja = CajaDeBarco(tug);
            if (caja?.inventory != null)
            {
                int total = 0;
                foreach (var it in caja.inventory.itemList)
                    if (it != null && it.info != null && it.info.shortname == shortname) total += it.amount;
                return total;
            }

            var b = DuenoDe(tug);
            if (b == null) return 0;
            int hay;
            b.Stock().TryGetValue(shortname, out hay);
            return hay;
        }

        /// <summary>Texto del stock real: lee la caja del barco, con respaldo en los datos.</summary>
        private string StockTextoDe(Tugboat tug, Barco b)
        {
            var caja = CajaDeBarco(tug);
            if (caja?.inventory != null)
            {
                if (caja.inventory.itemList.Count == 0) return "vacio";
                return string.Join(", ", caja.inventory.itemList
                    .Where(i => i != null && i.info != null)
                    .GroupBy(i => i.info.shortname)
                    .Select(g => g.Key + ":" + g.Sum(i => i.amount))
                    .ToArray());
            }
            return StockTexto(b);
        }

        private static string StockTexto(Barco b)
        {
            if (b == null || b.Caja == null || b.Caja.Count == 0) return "vacio";
            return string.Join(", ", b.Caja.Select(kv => kv.Key + ":" + kv.Value).ToArray());
        }

        /// <summary>Admin/RCON: bt.caja_add &lt;netid&gt; &lt;shortname&gt; &lt;cantidad&gt;.
        /// Sirve para probar el consumo sin tener que usar la UI.</summary>
        [ConsoleCommand("bt.caja_add")]
        private void CmdCajaAdd(ConsoleSystem.Arg arg)
        {
            ulong id;
            if (!ulong.TryParse(arg.GetString(0, "0"), out id))
            {
                PrintWarning("bt.caja_add <netid> <shortname> <cantidad>");
                return;
            }

            var tug = BaseNetworkable.serverEntities.OfType<Tugboat>().FirstOrDefault(x => x != null && x.net.ID.Value == id);
            var b = DuenoDe(tug);
            if (b == null) { PrintWarning($"bt.caja_add: no hay barco registrado con net {id}"); return; }

            string shortname = arg.GetString(1, "");
            int cantidad;
            if (string.IsNullOrEmpty(shortname) || !int.TryParse(arg.GetString(2, "0"), out cantidad) || cantidad <= 0)
            {
                PrintWarning("bt.caja_add <netid> <shortname> <cantidad>");
                return;
            }

            var caja = AsegurarCaja(tug);
            if (caja?.inventory == null) { PrintWarning("bt.caja_add: el barco no tiene caja"); return; }

            var def = ItemManager.FindItemDefinition(shortname);
            if (def == null) { PrintWarning($"bt.caja_add: no existe el item '{shortname}'"); return; }

            var item = ItemManager.Create(def, cantidad, 0UL);
            if (item == null) { PrintWarning("bt.caja_add: no se pudo crear el item"); return; }

            int antes = StockDe(tug, shortname);
            if (!item.MoveToContainer(caja.inventory)) { item.Remove(); PrintWarning("bt.caja_add: la caja lo rechazo"); return; }

            PrintWarning($"bt.caja_add: net {id} -> {shortname} {antes} -> {StockDe(tug, shortname)} (mantenimiento [{StockTextoDe(tug, b)}])");
        }

        /// <summary>Cuanto dura la caja: el minimo de (stock / consumo) entre los materiales.</summary>
        private int IntervalosRestantes(Tugboat tug)
        {
            var req = _config.Mantenimiento.MaterialesPorIntervalo;
            if (req == null || req.Count == 0) return 0;

            int minimo = int.MaxValue;
            foreach (var m in req)
            {
                if (m.Cantidad <= 0) continue;
                minimo = Math.Min(minimo, StockDe(tug, m.Shortname) / m.Cantidad);
            }
            return minimo == int.MaxValue ? 0 : minimo;
        }
        #endregion

        #region Conteo de barcos
        private void OnEntitySpawned(Tugboat tug) => _tugboatsEnServidor++;

        private void OnEntityKilled(BaseEntity entidad, HitInfo info)
        {
            if (entidad is Tugboat)
                _tugboatsEnServidor = Math.Max(0, _tugboatsEnServidor - 1);
        }
        #endregion

        #region Geografia
        private MonumentInfo VillaMasCerca(Vector3 pos)
        {
            MonumentInfo mejor = null;
            float mejorDist = float.MaxValue;

            foreach (var m in TerrainMeta.Path.Monuments)
            {
                if (m == null || !m.IsSafeZone) continue;
                var texto = m.displayPhrase?.english;
                if (string.IsNullOrEmpty(texto) || texto.IndexOf("Fishing Village", StringComparison.OrdinalIgnoreCase) < 0) continue;

                float d = Vector3.Distance(pos, m.transform.position);
                if (d < mejorDist) { mejorDist = d; mejor = m; }
            }
            return mejor;
        }

        private static bool EsVillaGrande(MonumentInfo villa)
            => (villa.displayPhrase?.english ?? "").IndexOf("large", StringComparison.OrdinalIgnoreCase) >= 0;

        private Vector3? PuntoLibre(MonumentInfo villa, string tipo)
        {
            List<Vector3> puntos;
            if (_config.PuntosDeAparicion == null || !_config.PuntosDeAparicion.TryGetValue(tipo, out puntos) || puntos == null)
                return null;

            foreach (var local in puntos)
            {
                var mundo = villa.transform.localToWorldMatrix.MultiplyPoint3x4(local);
                var cerca = BuscarEntidades<BaseBoat>(mundo, 12f);
                bool ocupado = cerca.Count > 0;
                if (!ocupado) return mundo;
            }
            return null;
        }

        private static List<T> BuscarEntidades<T>(Vector3 pos, float radio) where T : BaseEntity
        {
            int hits = Physics.OverlapSphereNonAlloc(pos, radio, Vis.colBuffer, -1, QueryTriggerInteraction.Collide);
            var lista = new List<T>();
            for (int i = 0; i < hits; i++)
            {
                var e = Vis.colBuffer[i]?.ToBaseEntity() as T;
                if (e != null && !lista.Contains(e)) lista.Add(e);
                Vis.colBuffer[i] = null;
            }
            return lista;
        }
        private static void MarcarEnPantalla(BasePlayer p, Vector3 pos, string texto)
        {
            // Sin tocar el flag de admin: el original de imthenewguy lo saco en 1.0.12 porque
            // los cambios repetidos del flag crasheaban a los clientes cercanos. ddraw ya no
            // lo necesita.
            if (p == null) return;
            p.SendConsoleCommand("ddraw.text", 10f, Color.yellow, pos, texto);
        }
        #endregion

        #region Comandos admin
        /// <summary>Evita usar los comandos de admin en noclip: Rust puede tomar eso como cheat.</summary>
        private bool BloqueadoPorNoclip(BasePlayer p)
        {
            if (p == null) return true;
            if (!p.IsAdmin && !p.IsDeveloper && p.IsFlying)
            {
                PrintToChat(p, T(p, "DisableNoclip"));
                return true;
            }
            return false;
        }

        [ChatCommand("bt.spawnpoints")]
        private void CmdVerPuntos(BasePlayer p, string cmd, string[] args)
        {
            if (!EsAdmin(p)) { PrintToChat(p, T(p, "NoPermiso")); return; }
            if (BloqueadoPorNoclip(p)) return;

            var villa = VillaMasCerca(p.transform.position);
            if (villa == null) { PrintToChat(p, T(p, "NoVilla")); return; }

            var tipo = EsVillaGrande(villa) ? VILLA_GRANDE : VILLA_CHICA;
            List<Vector3> puntos;
            if (!_config.PuntosDeAparicion.TryGetValue(tipo, out puntos)) { PrintToChat(p, "No hay puntos para " + tipo); return; }

            foreach (var local in puntos)
                MarcarEnPantalla(p, villa.transform.localToWorldMatrix.MultiplyPoint3x4(local), "<size=20>X</size>");

            PrintToChat(p, $"{puntos.Count} puntos en {tipo}.");
        }

        [ChatCommand("bt.addspawnpoint")]
        private void CmdAgregarPunto(BasePlayer p, string cmd, string[] args)
        {
            if (!EsAdmin(p)) { PrintToChat(p, T(p, "NoPermiso")); return; }
            if (BloqueadoPorNoclip(p)) return;

            var villa = VillaMasCerca(p.transform.position);
            if (villa == null) { PrintToChat(p, T(p, "NoVilla")); return; }

            var tipo = EsVillaGrande(villa) ? VILLA_GRANDE : VILLA_CHICA;
            var local = villa.transform.InverseTransformPoint(p.transform.position);

            if (!_config.PuntosDeAparicion.ContainsKey(tipo))
                _config.PuntosDeAparicion[tipo] = new List<Vector3>();

            _config.PuntosDeAparicion[tipo].Add(local);
            SaveConfig();

            PrintToChat(p, T(p, "PuntoAgregado", tipo, local));
            MarcarEnPantalla(p, p.transform.position, "<size=20>X</size>");
        }

        /// <summary>Diagnostico por RCON: bt.diag &lt;steamid&gt;. Deja en el log del server
        /// lo que decide la compra: monumento, tipo, puntos y si estan ocupados.</summary>
        [ConsoleCommand("bt.diag")]
        private void CmdDiag(ConsoleSystem.Arg arg)
        {
            ulong id;
            if (!ulong.TryParse(arg.GetString(0, "0"), out id))
            {
                PrintWarning("bt.diag <steamid>");
                return;
            }

            var p = BasePlayer.FindByID(id) ?? BasePlayer.FindSleeping(id);
            if (p == null) { PrintWarning($"bt.diag: jugador {id} no encontrado"); return; }

            var pos = p.transform.position;
            PrintWarning($"=== bt.diag {p.displayName} ({id}) pos {pos} ===");

            foreach (var m in TerrainMeta.Path.Monuments)
            {
                if (m == null) continue;
                var nombre = m.displayPhrase?.english ?? "(sin nombre)";
                if (nombre.IndexOf("Fishing Village", StringComparison.OrdinalIgnoreCase) < 0) continue;
                PrintWarning($"villa '{nombre}' safezone={m.IsSafeZone} dist={Vector3.Distance(pos, m.transform.position):F1} pos={m.transform.position}");
            }

            var vendedores = BuscarEntidades<NPCTalking>(pos, 8f);
            PrintWarning($"NPCTalking en 8m: {string.Join(", ", vendedores.Select(v => v?.ShortPrefabName ?? "null").ToArray())}");

            var villa = VillaMasCerca(pos);
            if (villa == null) { PrintWarning("VillaMasCerca: NULL"); return; }

            var tipo = EsVillaGrande(villa) ? VILLA_GRANDE : VILLA_CHICA;
            List<Vector3> puntos;
            if (!_config.PuntosDeAparicion.TryGetValue(tipo, out puntos) || puntos == null)
            {
                PrintWarning($"sin puntos configurados para {tipo}");
                return;
            }

            PrintWarning($"villa elegida '{villa.displayPhrase?.english}' tipo {tipo} puntos {puntos.Count}");
            foreach (var local in puntos)
            {
                var mundo = villa.transform.localToWorldMatrix.MultiplyPoint3x4(local);
                var barcos = BuscarEntidades<BaseBoat>(mundo, 12f);
                PrintWarning($"  punto {mundo} libre={barcos.Count == 0} barcos={barcos.Count}");
            }
        }

        /// <summary>Estado de todos los Tugboats del mundo, para seguir el decay y la propiedad
        /// desde RCON: bt.barcos</summary>
        [ConsoleCommand("bt.barcos")]
        private void CmdBarcos(ConsoleSystem.Arg arg)
        {
            var tugs = UnityEngine.Object.FindObjectsOfType<Tugboat>();
            PrintWarning($"=== bt.barcos: {tugs.Length} Tugboat(s) ===");
            foreach (var t in tugs)
            {
                if (t == null) continue;
                var d = DuenoDe(t);
                var fs = t.GetFuelSystem();
                var caja = CajaDeBarco(t);
                int enCaja = caja != null ? caja.inventory.itemList.Count : -1;
                PrintWarning($"  net {t.net.ID.Value} pos {t.transform.position} vida {t.health:0}/{t.MaxHealth():0} " +
                             $"dueno {d?.Dueno ?? 0} equipo {d?.Equipo ?? 0} privilegio {t.OwnerID} " +
                             $"combustible {(fs != null ? fs.GetFuelAmount() : -1)} cajaFisica {enCaja} item(s) " +
                             $"mantenimiento [{StockTextoDe(t, d)}] reservado {_reservados.ContainsKey(t)}");
                var hijos = t.children != null && t.children.Count > 0
                    ? string.Join(" | ", t.children.Select(x => (x != null ? x.PrefabName + " -> " + x.GetType().Name : "null")).ToArray())
                    : "(sin hijos)";
                PrintWarning($"    hijos: {hijos}");
                PrintWarning($"    storageUnitPrefab={t.storageUnitPrefab?.Get()?.name ?? "null"} fuelStoragePrefab={t.fuelStoragePrefab?.Get()?.name ?? "null"}");
                var porRef = t.storageUnitInstance.Get(true);
                PrintWarning($"    storageUnitInstance.Get = {(porRef != null ? porRef.PrefabName + " / " + porRef.GetType().Name : "null")}");
            }
        }

        /// <summary>Diagnostico por RCON: asegura la caja nativa del barco y reporta el estado
        /// del vinculo, sin destruir nada. Prueba tambien el filtro de deposito.
        /// Uso: bt.caja_test [netid]</summary>
        [ConsoleCommand("bt.caja_test")]
        private void CmdCajaTest(ConsoleSystem.Arg arg)
        {
            string netid = arg.Args != null && arg.Args.Length > 0 ? arg.Args[0].ToString() : null;

            Tugboat tug = null;
            foreach (var t in UnityEngine.Object.FindObjectsOfType<Tugboat>())
                if (t != null && (netid == null || t.net.ID.Value.ToString() == netid)) { tug = t; break; }

            if (tug == null) { PrintWarning("bt.caja_test: no encontre el barco"); return; }

            var b = DuenoDe(tug);
            if (b == null) { PrintWarning("bt.caja_test: el barco no tiene datos"); return; }

            var antes = CajaDeBarco(tug);
            PrintWarning($"bt.caja_test: barco net {tug.net.ID.Value} storageUnitInstance antes = " +
                         $"{(antes != null ? antes.net.ID.Value.ToString() : "null")}");

            var caja = AsegurarCaja(tug);
            if (caja == null) { PrintWarning("bt.caja_test: AsegurarCaja devolvio null"); return; }
            if (caja.inventory == null) { PrintWarning("bt.caja_test: la caja no tiene inventario"); return; }

            PrintWarning($"bt.caja_test: caja net {caja.net.ID.Value} prefab {caja.PrefabName} " +
                         $"slots {caja.inventorySlots} cap {caja.inventory.capacity} " +
                         $"panel {caja.panelName} saving {caja.enableSaving} items {caja.inventory.itemList.Count} " +
                         $"vida {caja.health:0}/{caja.MaxHealth():0}");

            var vinc = tug.storageUnitInstance.Get(true);
            PrintWarning($"bt.caja_test: storageUnitInstance.Get = " +
                         $"{(vinc != null ? vinc.net.ID.Value + " / " + vinc.GetType().Name : "null")} " +
                         $"vinculo {(vinc == caja ? "OK" : "MAL")}");

            var padre = caja.GetParentEntity();
            PrintWarning($"bt.caja_test: parent = {(padre != null ? padre.PrefabName + " net " + padre.net.ID.Value : "null")}");

            var cols = caja.GetComponentsInChildren<Collider>(true);
            var rbs = caja.GetComponentsInChildren<Rigidbody>(true);
            var comps = caja.GetComponentsInChildren<MonoBehaviour>(true);
            PrintWarning($"bt.caja_test: componentes [{string.Join(",", comps.Select(c => c != null ? c.GetType().Name : "null").ToArray())}]");
            PrintWarning($"bt.caja_test: colliders {cols.Length} [" +
                         string.Join(",", cols.Select(x => x.GetType().Name + (x.isTrigger ? "/trigger" : "") + (x.enabled ? "/on" : "/off")).ToArray()) +
                         $"] rigidbodies {rbs.Length} localPos {caja.transform.localPosition}");

            // posicion real y visibilidad: el rowboat_storage es el storage interno del barco,
            // pensado para abrirse con E y NO para verse como un cofre.
            var rends = caja.GetComponentsInChildren<Renderer>(true);
            PrintWarning($"bt.caja_test: worldPos {caja.transform.position} renderers {rends.Length} [" +
                         string.Join(",", rends.Select(r => r.GetType().Name + (r.enabled ? "/on" : "/off")).ToArray()) +
                         "] " + (rends.Length > 0 ? "tamano " + rends[0].bounds.size : "sin mesh visible"));

            foreach (var pl in BasePlayer.activePlayerList)
            {
                if (pl == null) continue;
                PrintWarning($"bt.caja_test: jugador {pl.displayName} pos {pl.transform.position} " +
                             $"dist a caja {Vector3.Distance(pl.transform.position, caja.transform.position):0.00}m");
            }

            foreach (var it in caja.inventory.itemList)
                if (it != null && it.info != null)
                    PrintWarning($"  dentro: {it.info.shortname} x{it.amount}");

            // filtro: scrap NO es material de mantenimiento, no debe entrar
            var scrap = ItemManager.FindItemDefinition("scrap");
            if (scrap != null)
            {
                var prueba = ItemManager.Create(scrap, 5, 0UL);
                bool entro = prueba != null && prueba.MoveToContainer(caja.inventory);
                PrintWarning($"  filtro scrap: {(entro ? "ENTRO (mal)" : "rechazado (bien)")}");
                if (entro) prueba.Remove();
            }

            // filtro: wood SI debe entrar
            var wood = ItemManager.FindItemDefinition("wood");
            if (wood != null)
            {
                int antesWood = StockDe(tug, "wood");
                var prueba = ItemManager.Create(wood, 7, 0UL);
                bool entro = prueba != null && prueba.MoveToContainer(caja.inventory);
                PrintWarning($"  filtro wood: {(entro ? "entro (bien) " + antesWood + " -> " + StockDe(tug, "wood") : "RECHAZADO (mal)")}");
                if (entro && prueba != null) prueba.Remove();
            }
        }
        #endregion
    }
}

