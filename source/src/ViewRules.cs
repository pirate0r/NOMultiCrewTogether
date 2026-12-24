namespace NOMultiCrewTogether
{
    /// <summary>What this player's options and where they look from come down to. Apart from the game, so every combination can be tested.</summary>
    internal static class ViewRules
    {
        /// <param name="taken">Someone is in it.</param>
        /// <param name="inside">Looking from a seat or through a turret's camera, not from outside.</param>
        /// <param name="mine">The body of whoever looks.</param>
        /// <param name="throughCamera">They see their own body from outside, so with its head.</param>
        /// <param name="hasHead">A head that can be taken off.</param>
        public static bool ShowBody(bool taken, bool inside, bool mine, bool throughCamera, bool hasHead, bool showOwn, bool showCrew)
        {
            if (!taken || !inside)
                return taken;
            return mine ? showOwn && (throughCamera || hasHead) : showCrew;
        }

        public static bool StaysFirstPerson(bool option, bool lookedFromInside) => option && lookedFromInside;
    }
}
