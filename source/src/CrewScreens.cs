using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using NuclearOption.PhysicalHUD;
using UnityEngine;
using Object = UnityEngine.Object;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// A crew member's own HUD, cockpit screens and weapon controls, drawn on their own PC with the game's own parts.
    /// They pick their own targets: the HUD, map, screens and target camera use their list, while the aircraft keeps
    /// the pilot's for everything the pilot does.
    /// </summary>
    internal static partial class CrewScreens
    {
        private const float SendInterval = 0.05f;
        private static byte sequence;
        private static CrewInput lastInput;

        private static Aircraft? aircraft;
        private static List<Unit> crewTargets = new List<Unit>();
        private static List<Unit> pilotTargets = new List<Unit>();
        private static readonly List<GameObject> Spawned = new List<GameObject>();
        private static TargetCam? targetCam;
        private static Cockpit? cockpit;

        /// <summary>On a PC with BOTE, crew don't get the game's targeting camera, and the screen shows ships in its place.</summary>
        public static bool WithoutTargetCamera { get; private set; }
        private static ShipPictures? ships;
        private static TacScreen? shipScreen;
        private static bool shipsShown;

        /// <summary>The camera of an aircraft this player has just become the pilot of, until it has started.</summary>
        private static TargetCam? starting;

        private static CockpitWarningLights? warningLights;

        private static WeaponStation? station;

        /// <summary>The engine hasn't been started since they boarded, so nothing has power yet.</summary>
        private static bool unpowered;

        /// <summary>Whether this player is crew with screens of their own, lit or not.</summary>
        public static bool On => aircraft != null;

        public static bool Dark => unpowered && aircraft != null;

        /// <summary>Whether the HUD and screens over these weapons are a crew member's.</summary>
        public static bool Shows(WeaponManager weapons) => aircraft != null && aircraft.weaponManager == weapons;

        public static bool IsOwnStation(WeaponStation other) => aircraft != null && station == other;

        /// <summary>The weapon the HUD and screens show: this crew member's own, or the pilot's for anyone else.</summary>
        public static WeaponStation? ShownStation(WeaponManager weapons) => Shows(weapons) ? station : weapons.currentWeaponStation;

        /// <summary>The jammer or weapon they picked last. Which turret they have is for the host to say.</summary>
        private static WeaponStation? picked;

        /// <summary>The turret they asked the host for, or -1 for none, and how long to go by that without an answer.</summary>
        private static (int Turret, float Until) asked;
        private const float AnswerTime = 1f;
        private static CrewTriggers lastTriggers;
        private static float nextSend;
        private static bool noPictureLogged;

        private static readonly AccessTools.FieldRef<WeaponManager, List<Unit>> TargetListOf =
            AccessTools.FieldRefAccess<WeaponManager, List<Unit>>("targetList");
        private static readonly AccessTools.FieldRef<TargetCam, List<Unit>> CameraTargets =
            AccessTools.FieldRefAccess<TargetCam, List<Unit>>("targetList");
        private static readonly AccessTools.FieldRef<TargetCam, Camera> CameraOf =
            AccessTools.FieldRefAccess<TargetCam, Camera>("cam");
        private static readonly AccessTools.FieldRef<TargetCam, Camera> UiCameraOf =
            AccessTools.FieldRefAccess<TargetCam, Camera>("UICam");
        private static readonly AccessTools.FieldRef<TargetCam, GameObject> TargetCanvas =
            AccessTools.FieldRefAccess<TargetCam, GameObject>("canvasObjectTarget");
        private static readonly AccessTools.FieldRef<TargetCam, GameObject> LandingCanvas =
            AccessTools.FieldRefAccess<TargetCam, GameObject>("canvasObjectLanding");
        private static readonly AccessTools.FieldRef<TacScreen, GameObject> TargetDisplay =
            AccessTools.FieldRefAccess<TacScreen, GameObject>("targetCamDisplay");
        private static readonly AccessTools.FieldRef<TacScreen, GameObject> ClockDisplay =
            AccessTools.FieldRefAccess<TacScreen, GameObject>("timeObject");
        private static readonly AccessTools.FieldRef<TacScreen, bool> PictureHidesClock =
            AccessTools.FieldRefAccess<TacScreen, bool>("targetCamHidesTime");
        private static readonly AccessTools.FieldRef<TacScreen, TMPro.TextMeshProUGUI> ScreenText =
            AccessTools.FieldRefAccess<TacScreen, TMPro.TextMeshProUGUI>("timeDisplay");
        private static readonly AccessTools.FieldRef<Cockpit, GameObject> ScreenPrefab = GameMembers.ScreenPrefab();
        private static readonly AccessTools.FieldRef<StatusDisplay, AudioSource> DamageAlert =
            AccessTools.FieldRefAccess<StatusDisplay, AudioSource>("damageAlertSource");
        private static readonly AccessTools.FieldRef<CockpitWarningLights, Renderer[]> LightsOf =
            AccessTools.FieldRefAccess<CockpitWarningLights, Renderer[]>("lightRenderers");
        private static readonly AccessTools.FieldRef<Aircraft, StatusDisplay> StatusOf =
            AccessTools.FieldRefAccess<Aircraft, StatusDisplay>("statusDisplay");
        private static readonly AccessTools.FieldRef<Cockpit, TacScreen> TacScreenOf =
            AccessTools.FieldRefAccess<Cockpit, TacScreen>("tacScreen");
        private static readonly MethodInfo CockpitLost = AccessTools.Method(typeof(Cockpit), "Cockpit_OnAircraftDisable");
        private static readonly FieldInfo OnScan = AccessTools.Field(typeof(TargetDetector), "onScan");

        /// <summary>Whether this is the aircraft the player is crew on, as opposed to flying.</summary>
        private static bool IsCrewed(Aircraft? unit) => aircraft != null && unit == aircraft;

        /// <summary>The aircraft whose screens this player has as crew, or null.</summary>
        public static Aircraft? Boarded => aircraft;

        public static void Board(Aircraft target)
        {
            if (aircraft == target)
                return;
            Leave();
            aircraft = target;
            asked = default;

            pilotTargets = TargetListOf(target.weaponManager);
            crewTargets = new List<Unit>();
            TargetListOf(target.weaponManager) = crewTargets;

            unpowered = !target.Ignition;
            if (unpowered)
                Try("dark screens", () => CrewPower.Blank(CrewParts.Find<Cockpit>(target) is Cockpit inside && inside != null ? ScreenPrefab(inside) : null));
            else
                PowerOn();
        }

        private static void PowerOn()
        {
            unpowered = false;
            Try("target camera", StartTargetCamera);
            Try("HUD", StartHud);
            Try("cockpit screens", StartCockpitScreens);
            Try("warning lights", StartWarningLights);
            Plugin.Instance.StartCoroutine(CrewPower.CheckOlderHud());
            RearSeatHud.Forget();
            Try("rear seat HUD", RearSeatHud.Refresh);
        }

        /// <summary>The pilot has just started the engine. This player may be looking at the map or from outside.</summary>
        private static void PowerOnLate()
        {
            PowerOn();
            FlightHud.EnableCanvas(CrewView.InSeat && !DynamicMap.mapMaximized);
            DynamicMap.EnableCanvas(CrewView.InSeat || DynamicMap.mapMaximized);
            Try("start-up", () => CrewPower.Boot(aircraft!, Spawned));
        }

        /// <summary>For anything run while a message from the host is handled: an exception could cost the connection.</summary>
        public static void Try(string part, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Crew {part} failed: {e}");
            }
        }

        private static void StartTargetCamera()
        {
            targetCam = CrewParts.Find<TargetCam>(aircraft!);
            if (targetCam == null)
                return;
            CameraTargets(targetCam) = crewTargets;
            WithoutTargetCamera = OtherMods.Bote;
            if (WithoutTargetCamera)
            {
                // The cockpit screen still needs to know it.
                aircraft!.targetCam = targetCam;
                return;
            }
            // Still there from an earlier visit to the same aircraft.
            if (CameraOf(targetCam) != null)
            {
                aircraft!.targetCam = targetCam;
                UiCameraOf(targetCam).enabled = true;
            }
            else
                targetCam.Initialize();
        }

        /// <summary>What the game does for the pilot when they spawn.</summary>
        private static void StartHud()
        {
            SceneSingleton<CombatHUD>.i.SetAircraft(aircraft!);
            SceneSingleton<DynamicMap>.i.DeselectAllIcons();
            SceneSingleton<FlightHud>.i.SetAircraft(aircraft!);
            FlightHud.EnableCanvas(true);
            DynamicMap.EnableCanvas(true);

            AircraftParameters parameters = aircraft!.GetAircraftParameters();
            GameObject status = Object.Instantiate(parameters.StatusDisplay, Vector3.zero, Quaternion.identity);
            Spawned.Add(status);
            status.GetComponent<StatusDisplay>().Initialize(aircraft);

            if (parameters.HUDExtras != null)
                Spawned.Add(Object.Instantiate(parameters.HUDExtras, SceneSingleton<FlightHud>.i.GetHUDCenter()));

            GameObject? physical = PhysicalExtras(parameters);
            if (physical != null && SceneSingleton<PhysicalHUDRoot>.i != null)
            {
                GameObject extras = Object.Instantiate(physical, SceneSingleton<PhysicalHUDRoot>.i.HUDCenter);
                Spawned.Add(extras);
                extras.transform.localPosition = Vector3.zero;
                extras.transform.localRotation = Quaternion.identity;
                PhysicalHUDAppManager apps = extras.GetComponent<PhysicalHUDAppManager>();
                if (apps != null)
                    apps.Initialize(aircraft);
            }

            station = null;
            SceneSingleton<CombatHUD>.i.ShowWeaponStation(null);
        }

        private static GameObject? PhysicalExtras(AircraftParameters parameters)
        {
            GameObject? physical = parameters.physicalHUDExtras;
            if (physical == null && !string.IsNullOrEmpty(parameters.aircraftName))
            {
                physical = Resources.Load<GameObject>(parameters.aircraftName + "_PhysicalHUDExtras");
                if (physical == null)
                    physical = Resources.Load<GameObject>("PhysicalHUDExtras/" + parameters.aircraftName + "_PhysicalHUDExtras");
            }
            return physical;
        }

        private static void StartCockpitScreens()
        {
            // The screen shows the target camera, so it can't start without one.
            cockpit = CrewParts.Find<Cockpit>(aircraft!);
            if (cockpit == null || ScreenPrefab(cockpit) == null || aircraft!.targetCam == null)
                return;
            GameObject screen = Object.Instantiate(ScreenPrefab(cockpit), cockpit.transform);
            Spawned.Add(screen);
            TacScreen tac = screen.GetComponent<TacScreen>();
            tac.Initialize(aircraft, cockpit);
            cockpit.enabled = true;
            if (!WithoutTargetCamera)
                return;
            shipScreen = tac;
            if (TargetDisplay(tac) != null)
                Try("ship pictures", () => ships = ShipPictures.Put(TargetDisplay(tac).transform, ScreenText(tac) == null ? null : ScreenText(tac).font));
        }

        /// <summary>
        /// The ships come and go with the crew member's targets, as the camera's picture would. Straight on this one screen and
        /// not through the game's event for it, which other mods listen to.
        /// </summary>
        private static void ShowShips(bool show)
        {
            // Without pictures there's nothing to show but the camera's empty one.
            if (!WithoutTargetCamera || shipScreen == null || ships == null || show == shipsShown)
                return;
            shipsShown = show;
            TargetDisplay(shipScreen).SetActive(show);
            if (PictureHidesClock(shipScreen) && ClockDisplay(shipScreen) != null)
                ClockDisplay(shipScreen).SetActive(!show);
        }

        /// <summary>This crew member is the pilot now, and BOTE lets the pilot have the camera.</summary>
        private static void GetTargetCamera()
        {
            if (!WithoutTargetCamera)
                return;
            ShowShips(false);
            if (ships != null)
                Object.Destroy(ships.gameObject);
            ships = null;
            shipScreen = null;
            WithoutTargetCamera = false;
            starting = targetCam;
            FinishTargetCamera();
        }

        /// <summary>Every frame. The aircraft may only be theirs to the game a moment later, and until then the camera won't start.</summary>
        public static void FinishTargetCamera()
        {
            if (starting is null)
                return;
            if (starting != null && CameraOf(starting) == null)
                starting.Initialize();
            if (starting != null && CameraOf(starting) == null)
                return;
            if (starting != null)
                UiCameraOf(starting).enabled = true;
            starting = null;
        }

        private static readonly AccessTools.FieldRef<CockpitWarningLights, Renderer> TerrainLight =
            AccessTools.FieldRefAccess<CockpitWarningLights, Renderer>("terrainWarningRenderer");

        /// <summary>
        /// The game starts them as the aircraft spawns; this runs later, when someone takes a seat. By then a light can be gone
        /// with a part of the aircraft (seen on the Medusa after its AI pilot ejected), which stopped the game's start at the
        /// first one. The lights that are left start.
        /// </summary>
        private static void StartWarningLights()
        {
            warningLights = aircraft!.cockpitWarningLights;
            if (warningLights == null)
                return;
            MendWarningLights(warningLights, ref LightsOf(warningLights), ref TerrainLight(warningLights));
            warningLights.CockpitWarningLight_OnInitialize();
        }

        /// <summary>
        /// The game's lights switch every light on their list and read the terrain light every frame, without checking
        /// that they are still there. One lost with a part of the aircraft stops all of them for good. So a lost light comes
        /// off the list, and a lost terrain light gets a stand-in that draws nothing, and the game's own code runs on as it is.
        /// </summary>
        private static void MendWarningLights(CockpitWarningLights lights, ref Renderer[] list, ref Renderer terrain)
        {
            if (list == null)
                list = Array.Empty<Renderer>();
            else if (Array.Exists(list, light => light == null))
                list = list.Where(light => light != null).ToArray();
            if (terrain == null)
            {
                var standIn = new GameObject("NOMultiCrewTogether terrain light stand-in");
                standIn.transform.SetParent(lights.transform, false);
                // No mesh, so nothing is drawn whether the game switches it on or off.
                terrain = standIn.AddComponent<MeshRenderer>();
                terrain.enabled = false;
                Plugin.Log.LogInfo($"Warning lights of {lights.name}: the terrain light is gone, the rest go on without it.");
            }
        }

        /// <summary>
        /// For every cockpit whose lights run on this PC, a solo pilot's too.
        /// The game only runs this for the aircraft this PC's player sits in.
        /// </summary>
        [HarmonyPatch(typeof(CockpitWarningLights), "Update")]
        private static class KeepLightsRunning
        {
            private static void Prefix(CockpitWarningLights __instance, ref Renderer[] ___lightRenderers, ref Renderer ___terrainWarningRenderer) =>
                MendWarningLights(__instance, ref ___lightRenderers, ref ___terrainWarningRenderer);
        }

        public static void Leave()
        {
            if (aircraft is null)
                return;
            Aircraft left = aircraft;
            // First, because whatever the rest does, the aircraft must get the pilot's targets back.
            if (left != null)
                TargetListOf(left.weaponManager) = pilotTargets;
            aircraft = null;
            TakeDown(left!);
        }

        /// <summary>
        /// This crew member is the aircraft's pilot now. They keep the screens they have, which are the game's own, and
        /// their targets become the aircraft's. From here on the game looks after both as it does for any pilot.
        /// </summary>
        public static void BecomePilot(Aircraft flown)
        {
            if (!IsCrewed(flown))
                return;
            Try("rear seat HUD", RearSeatHud.Restore);
            if (unpowered)
                PowerOn();
            Try("target camera", GetTargetCamera);
            aircraft = null;
            Try("laser", () => CrewMates.FollowPilot(flown));
            StatusOf(flown) = Spawned.Select(s => s == null ? null : s.GetComponent<StatusDisplay>()).FirstOrDefault(s => s != null)!;
            TacScreen? screen = Spawned.Select(s => s == null ? null : s.GetComponent<TacScreen>()).FirstOrDefault(s => s != null);
            if (cockpit != null && screen != null)
            {
                TacScreenOf(cockpit) = screen;
                flown.onDisableUnit += (Action<Unit>)Delegate.CreateDelegate(typeof(Action<Unit>), cockpit, CockpitLost);
            }
            station = null;
            targetCam = null;
            cockpit = null;
            warningLights = null;
            Spawned.Clear();
            RearSeatHud.Forget();
            flown.weaponManager.TargetListChanged();
            SceneSingleton<CombatHUD>.i.ShowWeaponStation(flown.weaponManager.currentWeaponStation);
        }

        /// <summary>The old pilot's screens, for an aircraft that flies on without them. The game only removes those with the aircraft.</summary>
        public static void LeaveAsPilot(Aircraft left)
        {
            targetCam = left.targetCam;
            cockpit = CrewParts.Find<Cockpit>(left);
            warningLights = left.cockpitWarningLights;
            if (StatusOf(left) != null)
                Spawned.Add(StatusOf(left).gameObject);
            if (cockpit != null && TacScreenOf(cockpit) != null)
            {
                Spawned.Add(TacScreenOf(cockpit).gameObject);
                left.onDisableUnit -= (Action<Unit>)Delegate.CreateDelegate(typeof(Action<Unit>), cockpit, CockpitLost);
            }
            // The game keeps no reference to these two, but nothing else of theirs is in there.
            AircraftParameters parameters = left.GetAircraftParameters();
            AddCopies(parameters.HUDExtras, SceneSingleton<FlightHud>.i.GetHUDCenter());
            if (SceneSingleton<PhysicalHUDRoot>.i != null)
                AddCopies(PhysicalExtras(parameters), SceneSingleton<PhysicalHUDRoot>.i.HUDCenter);
            TakeDown(left);
        }

        private static void AddCopies(GameObject? prefab, Transform parent)
        {
            if (prefab == null)
                return;
            foreach (Transform child in parent)
            {
                if (child.name == prefab.name + "(Clone)")
                    Spawned.Add(child.gameObject);
            }
        }

        private static void TakeDown(Aircraft left)
        {
            Try("HUD clean-up", () => CleanUpHud(left));
            Try("target camera clean-up", StopTargetCamera);
            // The pictures go with the screen they're on.
            ships = null;
            shipScreen = null;
            shipsShown = false;
            WithoutTargetCamera = false;
            starting = null;
            if (left != null)
                left.targetCam = null;
            if (cockpit != null)
                cockpit.enabled = false;
            if (warningLights != null)
            {
                warningLights.enabled = false;
                SwitchOff(LightsOf(warningLights));
            }

            station = null;
            targetCam = null;
            cockpit = null;
            warningLights = null;
            Spawned.Clear();
            RearSeatHud.Forget();
        }

        private static void CleanUpHud(Aircraft left)
        {
            CombatHUD hud = SceneSingleton<CombatHUD>.i;
            // By reference, because the aircraft may be gone already. If they fly their own by now, the HUD is for that.
            if (hud != null && ReferenceEquals(hud.aircraft, left))
            {
                hud.ClearIcons();
                hud.RemoveAircraft();
                FlightHud.EnableCanvas(false);
                DynamicMap.EnableCanvas(DynamicMap.mapMaximized);
            }

            if (left != null)
            {
                // The game only drops these together with the aircraft, so some never let go of it by themselves.
                Unsubscribe(left);
                Unsubscribe(left.GetMissileWarningSystem());
                Unsubscribe(left.weaponManager);
                Unsubscribe(left.countermeasureManager);
            }
            Unsubscribe(targetCam);
            CrewPower.Going(Spawned);
            foreach (GameObject spawned in Spawned.Where(s => s != null))
            {
                StatusDisplay status = spawned.GetComponent<StatusDisplay>();
                if (status != null && DamageAlert(status) != null)
                    Object.Destroy(DamageAlert(status));
                Object.Destroy(spawned);
            }
        }

        /// <summary>
        /// What the flight deck screen shows of the locked targets, and the text and boxes over it if the game draws those
        /// separately. False while that screen shows something else, such as the landing camera.
        /// </summary>
        public static bool TargetPicture(out Texture picture, out Texture? symbols)
        {
            picture = null!;
            symbols = null;
            if (targetCam == null || CameraOf(targetCam) == null || !CameraOf(targetCam).enabled
                || TargetCanvas(targetCam) == null || !TargetCanvas(targetCam).activeSelf)
                return false;
            Texture camera = CameraOf(targetCam).targetTexture;
            Texture ui = UiCameraOf(targetCam).targetTexture;
            picture = camera != null ? camera : ui;
            symbols = ui != null && ui != picture ? ui : null;
            if (picture == null && !noPictureLogged)
            {
                noPictureLogged = true;
                Plugin.Log.LogError("The target camera has no picture of its own to show. The game has probably been updated.");
                SelfCheck.Fail(typeof(CrewScreens));
            }
            return picture != null;
        }

        private static void StopTargetCamera()
        {
            if (targetCam == null || CameraOf(targetCam) == null)
                return;
            targetCam.CancelTarget();
            CameraOf(targetCam).enabled = false;
            UiCameraOf(targetCam).enabled = false;
            // They hold on to this visit's target list, and the game makes new ones when they're missing.
            Object.Destroy(TargetCanvas(targetCam));
            Object.Destroy(LandingCanvas(targetCam));
            TargetCanvas(targetCam) = null!;
            LandingCanvas(targetCam) = null!;
            targetCam.enabled = false;
        }

        private static void SwitchOff(Renderer[] lights)
        {
            foreach (Renderer light in lights)
            {
                // One can be gone with a part of the aircraft.
                if (light != null)
                    light.enabled = false;
            }
        }

        /// <summary>Removes what this crew member's screens added to the source's events.</summary>
        private static void Unsubscribe(object? source)
        {
            for (Type? type = source?.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
            {
                foreach (FieldInfo field in AccessTools.GetDeclaredFields(type))
                {
                    if (field.IsStatic || !typeof(MulticastDelegate).IsAssignableFrom(field.FieldType)
                        || !(field.GetValue(source) is Delegate handlers))
                        continue;
                    Delegate[] all = handlers.GetInvocationList();
                    Delegate[] keep = all.Where(handler => !IsOurs(handler.Target)).ToArray();
                    if (keep.Length < all.Length)
                        field.SetValue(source, Delegate.Combine(keep));
                }
            }
        }

        private static bool IsOurs(object? target) =>
            target is Component component && component != null
            && (component == warningLights || component == SceneSingleton<CombatHUD>.i || Spawned.Any(s => s != null && component.transform.IsChildOf(s.transform)));

        /// <summary>Every frame while crew: the game's own keys, for whatever this crew member has.</summary>
        public static void Update(uint me, Crew crew)
        {
            if (aircraft == null || aircraft.disabled || GameManager.playerInput == null)
                return;
            if (unpowered)
            {
                if (!aircraft.Ignition)
                    return;
                PowerOnLate();
            }
            ShowShips(crewTargets.Any(unit => unit != null && !unit.disabled));

            bool canAct = CrewView.InSeat && GameManager.flightControlsEnabled && !CrewKeys.Typing;
            if (canAct && crew.SeatOf(me) >= 0)
            {
                // The game leaves a long press to the pilot's weapon wheel, which crew don't have.
                if (GameManager.playerInput.GetButtonUp("Next Weapon"))
                    PickWeapon(me, crew, 1);
                else if (GameManager.playerInput.GetButtonUp("Previous Weapon"))
                    PickWeapon(me, crew, -1);
            }
            if (crew.TurretOf(me) == asked.Turret)
                asked = default;
            ShowStation(CurrentStation(me, crew));

            if (aircraft.countermeasureManager.StationCount > 0)
                aircraft.countermeasureManager.UpdateHUD();

            CrewTriggers triggers = CrewTriggers.None;
            if (canAct)
            {
                // The game's own rule, so clicking in a menu doesn't shoot.
                bool fire = GameManager.playerInput.GetButton("Fire") && !CrewWindow.HasMouse()
                    && (!PlayerSettings.menuWeaponSafety || !CrewWindow.CursorStopsFire());
                if (fire && station != null)
                    triggers |= crew.TurretOf(me) >= 0 ? CrewTriggers.Turret : CrewRules.IsJammer(station) ? CrewTriggers.Jammer : CrewTriggers.Weapon;

                if (crew.Controls(me, CrewSystem.Countermeasures))
                {
                    if (GameManager.playerInput.GetButton("Countermeasures"))
                        triggers |= CrewTriggers.Countermeasures;
                    if (GameManager.playerInput.GetButtonDown("Next Countermeasure"))
                        CrewClient.Send(CrewAction.NextCountermeasure);
                }
                if (crew.Controls(me, CrewSystem.Radar) && GameManager.playerInput.GetButtonDown("Radar"))
                    CrewClient.Send(CrewAction.ToggleRadar);
            }

            bool turret = crew.TurretOf(me) >= 0;
            Vector3 aim = turret && CrewView.InSeat ? CrewView.GunAim(CrewTurrets.GunOf(me), station) : Vector3.zero;
            if (turret)
                CrewTurrets.Steer(me, aim, (triggers & CrewTriggers.Turret) != 0);
            CrewPilot.OwnTrigger(aircraft, me, triggers, station?.Number ?? 0);

            bool hasControls = station != null || crew.Controls(me, CrewSystem.Countermeasures);
            if ((triggers & ~lastTriggers & CrewTriggers.Weapon) != 0 && station != null && !CrewGuns.IsGun(station))
                CrewGuns.Pulled(station.Number);
            byte number = station?.Number ?? 0;
            bool shot = CrewGuns.TakeShotToTell();
            if (shot && number != lastInput.Station)
            {
                // They switched right after it, and the count below is the new weapon's.
                lastInput.Sequence = ++sequence;
                lastInput.Shots = CrewGuns.ShotsOf(lastInput.Station);
                CrewClient.Send(lastInput, true);
            }
            bool mustArrive = shot || triggers != lastTriggers;
            if ((hasControls && Time.unscaledTime >= nextSend) || mustArrive)
            {
                nextSend = Time.unscaledTime + SendInterval;
                lastTriggers = triggers;
                lastInput = new CrewInput { Sequence = ++sequence, Triggers = triggers, Station = number, Shots = CrewGuns.ShotsOf(number), Aim = aim };
                CrewClient.Send(lastInput, mustArrive);
            }
        }

        /// <summary>The aircraft the player flies, else the one they crew.</summary>
        private static bool GetOwnAircraft(out Aircraft own)
        {
            if (GameManager.GetLocalAircraft(out own) && !own.disabled)
                return true;
            if (aircraft != null)
            {
                own = aircraft;
                return true;
            }
            return GameManager.GetLocalAircraft(out own);
        }

        private static bool IsOwnUnit(Unit unit) => (unit is Aircraft of && IsCrewed(of)) || GameManager.IsLocalAircraft(unit);

        private static bool IsOwnAircraft(Aircraft unit) => IsCrewed(unit) || GameManager.IsLocalAircraft(unit);

        private static bool HasOwnAuthority(NetworkIdentity identity) =>
            identity.HasAuthority || (aircraft != null && identity == aircraft.Identity);

        private static Player? PlayerAboard(Aircraft of) =>
            IsCrewed(of) && GameManager.GetLocalPlayer(out Player me) ? me : of.Player;

        /// <summary>Parts of the game's HUD that only work for the aircraft you fly, made to work for the one you crew.</summary>
        [HarmonyPatch]
        private static class HudForCrew
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(CameraCockpitState), nameof(CameraCockpitState.EnterState));
                // Moving the stick in an outside view would otherwise let go of the aircraft, as it does for spectators.
                yield return AccessTools.Method(typeof(CameraChaseState), nameof(CameraChaseState.UpdateState));
                yield return GameMembers.OrbitInputs();
                yield return AccessTools.Method(typeof(CameraStateManager), nameof(CameraStateManager.SwitchState));
                yield return AccessTools.Method(typeof(DynamicMap), nameof(DynamicMap.Minimize));
                // The map's jump key is for spectators.
                yield return AccessTools.Method(typeof(DynamicMap), "MapControls");
                yield return AccessTools.Method(typeof(PhysicalHUDRoot), "LateUpdate");
                yield return AccessTools.Method(typeof(PylonIndicator), nameof(PylonIndicator.Start));
                yield return AccessTools.Method(typeof(WeaponStation), nameof(WeaponStation.Updated));
                yield return AccessTools.Method(typeof(CockpitWarningLights), nameof(CockpitWarningLights.CockpitWarningLight_OnInitialize));
                yield return AccessTools.Method(typeof(TargetCam), nameof(TargetCam.Initialize));
                yield return AccessTools.Method(typeof(TargetCam), "Update");
                // The start-up text has the pilot's name in it, and there's no player in the seat when the AI flies. The
                // crew member's own name, as the pilot sees theirs.
                yield return AccessTools.Method(typeof(BootHandler), "ProcessBootSequence");
            }

            private static Dictionary<MethodInfo, MethodInfo> Swaps() => new Dictionary<MethodInfo, MethodInfo>
            {
                [AccessTools.Method(typeof(GameManager), nameof(GameManager.GetLocalAircraft))] = Ours(nameof(GetOwnAircraft)),
                [AccessTools.Method(typeof(GameManager), nameof(GameManager.IsLocalAircraft), new[] { typeof(Aircraft) })] = Ours(nameof(IsOwnAircraft)),
                [AccessTools.Method(typeof(GameManager), nameof(GameManager.IsLocalAircraft), new[] { typeof(Unit) })] = Ours(nameof(IsOwnUnit)),
                [AccessTools.PropertyGetter(typeof(NetworkIdentity), nameof(NetworkIdentity.HasAuthority))] = Ours(nameof(HasOwnAuthority)),
                [AccessTools.PropertyGetter(typeof(Aircraft), nameof(Aircraft.Player))] = Ours(nameof(PlayerAboard)),
            };

            private static MethodInfo Ours(string name) => AccessTools.Method(typeof(CrewScreens), name);

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
            {
                Dictionary<MethodInfo, MethodInfo> swaps = Swaps();
                List<CodeInstruction> result = code.ToList();
                int swapped = 0;
                foreach (CodeInstruction instruction in result)
                {
                    if (!(instruction.operand is MethodInfo called) || !swaps.TryGetValue(called, out MethodInfo ours))
                        continue;
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = ours;
                    swapped++;
                }
                if (swapped == 0)
                {
                    Plugin.Log.LogError($"Nothing to change in {original.DeclaringType?.Name}.{original.Name}. The game has probably been updated.");
                    SelfCheck.Fail();
                }
                return result;
            }
        }

        /// <summary>The game removes this from other players' aircraft. Crew need it, so it only goes to sleep.</summary>
        [HarmonyPatch(typeof(TargetCam), "Update")]
        private static class KeepTargetCamera
        {
            private static bool Prefix(TargetCam __instance, Aircraft ___aircraft, Camera ___cam)
            {
                if (___aircraft == null || !(CrewRules.HasCrewSeats(___aircraft) || CrewDrones.Awaited(___aircraft)) || IsOwnAircraft(___aircraft))
                    return true;
                if (___cam != null)
                    ___cam.enabled = false;
                __instance.enabled = false;
                return false;
            }
        }

        /// <summary>It keeps listening to the landing gear after a crew member leaves.</summary>
        [HarmonyPatch(typeof(TargetCam), nameof(TargetCam.SetLandingCam))]
        private static class NoLandingCameraOutside
        {
            private static bool Prefix(Aircraft ___aircraft) => IsOwnAircraft(___aircraft) && !(WithoutTargetCamera && IsCrewed(___aircraft));
        }

        /// <summary>The game uses the camera of the aircraft on the HUD without checking that it has started.</summary>
        [HarmonyPatch]
        private static class NoTargetCamera
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(TargetCam), nameof(TargetCam.SetTargetCam));
                yield return AccessTools.Method(typeof(TargetCam), nameof(TargetCam.CancelTarget));
            }

            private static bool Prefix(Aircraft ___aircraft, Camera ___cam) =>
                !(WithoutTargetCamera && IsCrewed(___aircraft)) && (starting is null || ___cam != null);
        }

        /// <summary>The same for the cockpit's warning lights, which the game also removes.</summary>
        [HarmonyPatch(typeof(CockpitWarningLights), nameof(CockpitWarningLights.CockpitWarningLight_OnInitialize))]
        private static class KeepWarningLights
        {
            private static bool Prefix(Renderer[] ___lightRenderers, Aircraft ___aircraft)
            {
                if (!CrewRules.HasCrewSeats(___aircraft) || IsOwnAircraft(___aircraft))
                    return true;
                SwitchOff(___lightRenderers);
                return false;
            }
        }
    }
}
