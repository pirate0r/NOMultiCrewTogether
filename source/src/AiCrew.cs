using NuclearOption.Networking;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// AI crew isn't in this version. The rest of the mod asks here whether the AI flies for a crew, and every answer is the
    /// one it gets with AI crew switched off. PCs send each other the same messages either way.
    /// </summary>
    internal static class AiCrew
    {
        public static bool Installed => false;

        public static bool On => false;

        public static void Apply() { }

        public static void Hear(CrewHostOptions options) { }

        public static void Forget() { }

        public static void Clear() { }

        public static bool RightPlace(Aircraft aircraft) => CrewRules.AtAirfield(aircraft);

        public static bool IsAiFlown(Aircraft aircraft) => false;

        public static bool Joinable(Player player, Aircraft aircraft) => false;

        public static bool FliesForCrew(Aircraft aircraft) => false;

        public static bool FliesFor(Aircraft aircraft) => false;

        public static uint OwnerOf(uint aircraftId) => 0;

        public static CrewNotice? HandOver(Crew crew, Aircraft aircraft, Player pilot) => CrewNotice.AiCrewOff;

        public static bool TakeBack(Crew crew, Aircraft aircraft, Player player) => false;

        public static void StartAi(Aircraft aircraft) { }

        public static void StopAi(Aircraft aircraft) { }

        public static void Dissolved(Aircraft aircraft) { }

        public static void Obey(Aircraft aircraft, CrewStick stick) { }

        public static bool Tick(Crew crew, Aircraft aircraft) => false;

        public static bool Order(Crew crew, Aircraft aircraft, uint from, Unit unit) => false;

        public static bool CopilotFlies(Aircraft aircraft, out bool axisMoved)
        {
            axisMoved = false;
            return false;
        }

        public static bool MayLaunch(Aircraft aircraft, WeaponStation station) => true;
    }
}
