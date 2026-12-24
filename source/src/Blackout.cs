using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>What someone sees after the pilot cut off their air: the screen goes dark until they're dead.</summary>
    internal static class Blackout
    {
        private static float started = -1f;

        public static void Start() => started = Time.time;

        public static void End() => started = -1f;

        public static void Draw()
        {
            if (started < 0f || Event.current.type != EventType.Repaint)
                return;
            float gone = (Time.time - started) / CrewExit.AirTime;
            // The host ends it when they die. This is for when that never comes.
            if (gone > 2f)
            {
                End();
                return;
            }
            Color before = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, Mathf.Clamp01(gone * 1.1f));
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = before;
        }
    }
}
