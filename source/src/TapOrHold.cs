namespace NOMultiCrewTogether
{
    internal enum Press { None, DoubleTap, Hold }

    /// <summary>Tells a double tap of one key from holding it. Each is reported once, and neither counts for the other.</summary>
    internal sealed class TapOrHold
    {
        private float lastDown = float.NegativeInfinity;
        private bool waiting;

        public Press Update(bool down, bool held, float now, float holdTime, float doubleTapTime)
        {
            if (down)
            {
                bool second = now - lastDown <= doubleTapTime;
                lastDown = second ? float.NegativeInfinity : now;
                waiting = !second;
                if (second)
                    return Press.DoubleTap;
            }
            if (!held)
                waiting = false;
            if (!waiting || now - lastDown < holdTime)
                return Press.None;
            waiting = false;
            lastDown = float.NegativeInfinity;
            return Press.Hold;
        }
    }
}
