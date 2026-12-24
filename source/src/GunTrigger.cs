namespace NOMultiCrewTogether
{
    /// <summary>
    /// A crew member's trigger as another PC knows it: whether it's held, and what it still has to make up for when the
    /// press and the release arrive together, or one of them not at all.
    /// </summary>
    internal sealed class GunTrigger
    {
        /// <summary>Without news for this long the trigger counts as released.</summary>
        private readonly float timeout;
        private bool held;
        private bool pulled;
        private float until;
        private int owed;
        private float owedUntil;

        public GunTrigger(float timeout) => this.timeout = timeout;

        /// <summary>
        /// What a count of shots adds to the one before it. They're counted for each weapon station, so after a switch there's
        /// nothing to compare: a shot of the old weapon must never set off the new one.
        /// </summary>
        public static int NewShots(byte station, byte shots, byte lastStation, byte lastShots) =>
            station == lastStation ? (byte)(shots - lastShots) : 0;

        /// <summary>News of the trigger. Shots is how many the crew member's own slow gun has fired since the last, or how often they pulled for a missile.</summary>
        public void Press(bool fires, int shots, float now)
        {
            bool starts = !IsHeld(now) && (fires || shots > 0);
            if (starts)
                pulled = true;
            if (fires || starts)
                until = now + timeout;
            held = fires;
            if (now > owedUntil)
                owed = 0;
            if (shots > 0)
            {
                owed += shots;
                owedUntil = now + timeout;
            }
        }

        public bool IsHeld(float now) => held && now <= until;

        /// <summary>For anything that's done with one call: held, or pulled since the last time this was asked.</summary>
        public bool Once(float now)
        {
            bool fire = UntilShot(now);
            pulled = false;
            return fire;
        }

        /// <summary>For fast guns: held, or pulled without a shot so far.</summary>
        public bool UntilShot(float now) => IsHeld(now) || (pulled && now <= until);

        /// <summary>For slow guns, which go shot by shot: the crew member's gun has fired more than this one.</summary>
        public bool Owes(float now) => owed > 0 && now <= owedUntil;

        /// <summary>The gun has fired here.</summary>
        public void Shot()
        {
            pulled = false;
            if (owed > 0)
                owed--;
        }
    }
}
