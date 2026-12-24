namespace NOMultiCrewTogether
{
    /// <summary>Numbers on messages that may arrive out of order. They count up and wrap around.</summary>
    internal static class Sequence
    {
        /// <summary>
        /// Whether this one was sent before the last one used, or is the same one again, and would undo something newer. After
        /// a silence of the timeout anything counts as new, because the sender may have started over.
        /// </summary>
        public static bool IsOld(byte sequence, byte last, float since, float timeout) =>
            since < timeout && unchecked((sbyte)(sequence - last)) <= 0;
    }
}
