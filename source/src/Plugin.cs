using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NOMultiCrewTogether
{
    [BepInPlugin(Guid, Name, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "nomulticrewtogether";
        public const string Name = "NOMultiCrewTogether";
        public const string Version = "0.27.0";

        private const float HostCheckInterval = 0.5f;

        internal static ManualLogSource Log = null!;
        internal static Plugin Instance = null!;

        private float nextHostCheck;

        private void Awake()
        {
            Log = Logger;
            Instance = this;
            CrewKeys.Bind(Config);
            OptionsPage.Bind(Config);
            CrewSerializers.Register();
            SelfCheck.PatchAll(new Harmony(Guid), typeof(Plugin).Assembly);
            Log.LogInfo($"{Name} {Version} loaded.");
        }

        private void Update()
        {
            HandsOnControls.LetGo();
            CrewKeys.LogClashesOnce();
            CrewScreens.Try("keys", KeyPage.Update);
            CrewScreens.Try("throttle size", ThrottleSize.Update);
            if (Time.unscaledTime >= nextHostCheck)
            {
                nextHostCheck = Time.unscaledTime + HostCheckInterval;
                CrewHost.Tick();
                CrewTurrets.Refresh();
                CrewTakeover.Refresh();
                BackScreens.Refresh();
                CrewBodies.Refresh();
                CrewScreens.Try("rear seat HUD", RearSeatHud.Refresh);
            }
            CrewScreens.Try("back screens", BackScreens.Update);
            CrewScreens.Try("map cursor", BackScreens.UpdateCursor);
            EjectView.Update();
            CrewClient.Update();
            CrewPilot.Update();
            CrewScreens.Try("other mods", OtherMods.Update);
            CrewScreens.Try("laser", CrewMates.Lase);
        }

        private void FixedUpdate() => CrewGuns.FixedUpdate();

        private void LateUpdate()
        {
            CrewScreens.Try("cargo bay camera", BayCamera.Update);
            CrewBodies.KeepHeadOff();
            CrewScreens.Try("hands", HandsOnControls.LateUpdate);
            CrewScreens.Try("forward HUD", ForwardHud.LateUpdate);
        }

        private void OnGUI()
        {
            Blackout.Draw();
            // First, so the crew list stays on top of it.
            CrewScreens.Try("turret view", TurretView.Draw);
            CrewScreens.Try("target names", TargetNames.Draw);
            CrewScreens.Try("cargo landing point", LoadSight.Draw);
            CrewHud.Draw();
            CrewWindow.Draw();
        }
    }
}
