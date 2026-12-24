using System.Reflection;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Private members of the game that more than one part of the mod reaches for, each named once. A part still makes its
    /// own handle from here when it loads, so a member the game no longer has breaks the parts that use it, as before, and
    /// the self check names them.
    /// </summary>
    internal static class GameMembers
    {
        public static AccessTools.FieldRef<Pilot, SkinnedMeshRenderer> PilotModel() => AccessTools.FieldRefAccess<Pilot, SkinnedMeshRenderer>("skinnedMeshRenderer");

        public static AccessTools.FieldRef<Pilot, float> PilotHitPoints() => AccessTools.FieldRefAccess<Pilot, float>("hitPoints");

        public static AccessTools.FieldRef<Aircraft, Canopy[]> Canopies() => AccessTools.FieldRefAccess<Aircraft, Canopy[]>("canopies");

        public static AccessTools.FieldRef<Aircraft, bool> Ejected() => AccessTools.FieldRefAccess<Aircraft, bool>("ejected");

        public static AccessTools.FieldRef<PilotBaseState, Aircraft> StateAircraft() => AccessTools.FieldRefAccess<PilotBaseState, Aircraft>("aircraft");

        public static AccessTools.FieldRef<PilotBaseState, Pilot> StatePilot() => AccessTools.FieldRefAccess<PilotBaseState, Pilot>("pilot");

        public static AccessTools.FieldRef<PilotBaseState, ControlInputs> StateInputs() => AccessTools.FieldRefAccess<PilotBaseState, ControlInputs>("controlInputs");

        public static AccessTools.FieldRef<PilotPlayerState, float> PilotStrength() => AccessTools.FieldRefAccess<PilotPlayerState, float>("pilotStrength");

        public static AccessTools.FieldRef<Cockpit, GameObject> ScreenPrefab() => AccessTools.FieldRefAccess<Cockpit, GameObject>("tacScreenUIPrefab");

        public static AccessTools.FieldRef<Turret, Transform> TurretPivot() => AccessTools.FieldRefAccess<Turret, Transform>("elevationTransform");

        /// <summary>The type of what's in it is private to the game.</summary>
        public static FieldInfo CockpitSticks() => AccessTools.Field(typeof(Cockpit), "joysticks");

        public static MethodInfo BootSequence() => AccessTools.Method(typeof(BootHandler), "ShowBootSequence");

        /// <summary>The game's AI, as it starts in a body when an aircraft spawns.</summary>
        public static MethodInfo StartingAi() => AccessTools.Method(typeof(Pilot), "SetStartingAiState");

        /// <summary>An outside view's own reading of the stick and mouse.</summary>
        public static MethodInfo OrbitInputs() => AccessTools.Method(typeof(CameraOrbitState), "Inputs");

        private static readonly MethodInfo SetUnitId = AccessTools.PropertySetter(typeof(Player), nameof(Player.UnitID));

        /// <summary>
        /// A player who no longer flies an aircraft stops naming it as theirs. The game takes away whatever this names when
        /// they disconnect or respawn.
        /// </summary>
        public static void ForgetUnit(Player player) => SetUnitId.Invoke(player, new object?[] { null });
    }
}
