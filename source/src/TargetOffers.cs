using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Rewired;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Handing targets from one crew member to another. The number row sends: a double tap the last target locked, holding
    /// the number all of them. Whoever gets them answers with the game's own target select and target cancel, which until
    /// then don't change their own targets. A tap answers one, holding the key all. How long is holding is the game's setting.
    /// </summary>
    internal static class TargetOffers
    {
        /// <summary>Oldest pick first, so the sender's last one also ends up as the last one here.</summary>
        private static readonly List<(uint From, Unit Unit)> Offers = new List<(uint, Unit)>();

        private static readonly TapOrHold[] Numbers = Enumerable.Range(0, Crew.NumberCount).Select(_ => new TapOrHold()).ToArray();

        private static int lookedFrame = -1;
        private static bool ownsSelect;
        private static bool ownsCancel;

        public static int Count => Offers.Count;

        public static (uint From, Unit Unit) First => Offers[0];

        public static void Clear() => Offers.Clear();

        public static void Receive(CrewOffer offer)
        {
            foreach (uint id in offer.Units.Reverse())
            {
                if (CrewRules.TryGetUnit(id, out Unit unit) && Offers.All(other => other.Unit != unit))
                    Offers.Add((offer.Player, unit));
            }
        }

        /// <summary>Every frame. What's gone or locked already needs no answer.</summary>
        public static void Check()
        {
            if (Offers.Count > 0)
            {
                List<Unit> own = CrewMates.OwnUnits().ToList();
                Offers.RemoveAll(offer => offer.Unit == null || offer.Unit.disabled || own.Contains(offer.Unit));
            }
            Look();
        }

        /// <summary>
        /// Once a frame, whoever asks first. A press that starts while something is offered is the answer until after the key
        /// is let go of, also when that was the last offer.
        /// </summary>
        private static void Look()
        {
            if (lookedFrame == Time.frameCount || GameManager.playerInput == null)
                return;
            lookedFrame = Time.frameCount;
            ownsSelect = Owns("Select", ownsSelect, true);
            ownsCancel = Owns("Cancel", ownsCancel, false);
        }

        private static bool Owns(string button, bool owns, bool accept)
        {
            Rewired.Player input = GameManager.playerInput;
            if (input.GetButtonDown(button))
            {
                // Nothing can be locked before the HUD runs, so they wait until then.
                CombatHUD hud = SceneSingleton<CombatHUD>.i;
                owns = Offers.Count > 0 && hud != null && hud.aircraft != null && !BootHandler.IsBooting && !CrewWindow.HasMouse();
            }
            if (!owns)
                return false;
            if (input.GetButtonTimedPressDown(button, PlayerSettings.pressDelay))
                Answer(accept, Offers.Count);
            else if (input.GetButtonUp(button) && !input.GetButtonTimedPressUp(button, PlayerSettings.pressDelay))
                Answer(accept, 1);
            return true;
        }

        private static void Answer(bool accept, int count)
        {
            List<Unit> units = Offers.Take(count).Select(offer => offer.Unit).ToList();
            Offers.RemoveRange(0, units.Count);
            CombatHUD hud = SceneSingleton<CombatHUD>.i;
            foreach (Unit unit in units)
            {
                if (accept && hud != null && unit != null && !unit.disabled && !hud.IsTargetSelected(unit))
                    hud.SelectUnit(unit);
            }
        }

        public static void NumberKeys(uint me, Crew crew)
        {
            if (!ReInput.isReady)
                return;
            float doubleTap = ReInput.mapping.GetInputBehavior(0, 0).buttonDoublePressSpeed;
            for (int digit = 0; digit < Numbers.Length; digit++)
            {
                KeyCode key = KeyCode.Alpha0 + digit;
                Press press = Numbers[digit].Update(Input.GetKeyDown(key), Input.GetKey(key), Time.unscaledTime, PlayerSettings.pressDelay, doubleTap);
                if (press != Press.None)
                    Send(me, crew, digit, press == Press.Hold);
            }
        }

        private static void Send(uint me, Crew crew, int digit, bool all)
        {
            uint number = digit == 0 ? 10u : (uint)digit;
            uint to = crew.PlayerAt(number);
            // The AI's number is the pilot seat's.
            bool toAi = to == 0 && crew.AiPilot && crew.Numbers.Length > Crew.PilotSeat && crew.Numbers[Crew.PilotSeat] == number;
            if (!toAi && (to == 0 || to == me))
            {
                CrewClient.Show(to == me ? $"You're number {digit} yourself." : $"Nobody is on {digit}.");
                return;
            }
            Unit[] units = CrewMates.OwnUnits().Where(unit => unit != null && !unit.disabled).Take(all ? int.MaxValue : 1).ToArray();
            if (units.Length == 0)
            {
                CrewClient.Show("No target locked.");
                return;
            }
            CrewClient.Send(new CrewOffer { Player = to, Units = units.Select(unit => unit.persistentID.Id).ToArray() });
            // The host says whether the AI has a weapon for it.
            if (!toAi)
                CrewClient.Show($"{(units.Length == 1 ? units[0].unitName : $"{units.Length} targets")} sent to {CrewHud.NameOf(to)}.");
        }

        /// <summary>Also keeps clicks on the crew window from picking targets behind it.</summary>
        [HarmonyPatch(typeof(CombatHUD), "TargetSelect")]
        private static class SelectAnswers
        {
            private static bool Prefix()
            {
                Look();
                return !ownsSelect && !CrewWindow.HasMouse();
            }
        }

        [HarmonyPatch(typeof(DynamicMap), "SelectFromMap")]
        private static class MapSelectAnswers
        {
            private static bool Prefix()
            {
                Look();
                return !ownsSelect;
            }
        }

        /// <summary>The game drops targets only when there are any, and this is the only place it does so for a key.</summary>
        [HarmonyPatch(typeof(ExtraUiInput), "Update")]
        private static class CancelAnswers
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
                Calls.Swap(code, AccessTools.PropertyGetter(typeof(CombatHUD), nameof(CombatHUD.HasTargets)),
                    AccessTools.Method(typeof(CancelAnswers), nameof(MayCancel)), "ExtraUiInput.Update");

            private static bool MayCancel(CombatHUD hud)
            {
                Look();
                return hud.HasTargets && !ownsCancel;
            }
        }
    }
}
