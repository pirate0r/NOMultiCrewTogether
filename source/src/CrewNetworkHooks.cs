using HarmonyLib;
using Mirage;
using NuclearOption.Networking;

namespace NOMultiCrewTogether
{
    /// <summary>Attaches to the game's own network start-up, where it registers its own messages.</summary>
    [HarmonyPatch(typeof(NetworkManagerNuclearOption))]
    internal static class CrewNetworkHooks
    {
        [HarmonyPostfix, HarmonyPatch("OnServerStarted")]
        private static void ServerStarted(NetworkManagerNuclearOption __instance) => CrewHost.Start(__instance.Server);

        [HarmonyPostfix, HarmonyPatch("OnServerAuthenticated")]
        private static void PlayerAccepted(INetworkPlayer player) => CrewHost.Greet(player);

        [HarmonyPostfix, HarmonyPatch("ClientStarted")]
        private static void ClientStarted(NetworkManagerNuclearOption __instance) => CrewClient.Start(__instance.Client);
    }
}
