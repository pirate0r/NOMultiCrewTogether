using System;
using System.Reflection;
using HarmonyLib;
using NuclearOption.UIStyleSystem;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The box that shows how far a gun can turn and tilt, with a cross where it points now, a frame around what the gunner
    /// sees and a diamond on the target. Parts of the box it can't aim into, such as its own aircraft, are red. Notches mark
    /// the aircraft's nose and sides. Worked out from the game's own limits for the gun.
    /// </summary>
    internal static class GunLimits
    {
        /// <summary>In degrees.</summary>
        private const int Step = 2;

        private static readonly Color Free = new Color(0f, 0f, 0f, 0.35f);
        private static readonly Color Blocked = new Color(0.8f, 0.1f, 0.1f, 0.35f);

        private static readonly AccessTools.FieldRef<Turret, Transform> PivotOf = GameMembers.TurretPivot();
        private static readonly AccessTools.FieldRef<Turret, FiringCone[]> ConesOf = AccessTools.FieldRefAccess<Turret, FiringCone[]>("firingCones");
        private static readonly AccessTools.FieldRef<Turret, float> LowestOf = AccessTools.FieldRefAccess<Turret, float>("minElevation");
        private static readonly AccessTools.FieldRef<Turret, float> HighestOf = AccessTools.FieldRefAccess<Turret, float>("maxElevation");
        private static readonly FieldInfo Alignment = AccessTools.Field(typeof(Turret), "alignmentType");

        private static Turret? gun;
        private static Texture2D? shape;

        /// <summary>The way the middle of the picture faces, and how much the box covers, in degrees from there.</summary>
        private static float middle;
        private static Rect span;

        public static void Draw(Turret turret, float centre, float top, float height)
        {
            if (turret != gun)
                Measure(turret);
            if (shape == null)
                return;

            float width = height * Mathf.Clamp(span.width / span.height, 0.5f, 3f);
            var box = new Rect(centre - width / 2f, top, width, height);
            Color before = GUI.color;
            GUI.DrawTexture(box, shape, ScaleMode.StretchToFill, true);

            float line = HudLines.Width;
            GUI.color = ThemeManager.Active.ColorTheme.AllClear;
            HudLines.Frame(box);
            Notches(turret, box, line);
            DrawView(turret, box);
            DrawTarget(turret, box);

            GUI.color = ThemeManager.Active.ColorTheme.AllClear;
            Vector2 aim = Angles(turret, PivotOf(turret).forward);
            float x = AcrossBox(box, aim.x), y = DownBox(box, aim.y);
            float arm = height * 0.07f;
            // Still turning, or it can't get there.
            if (!turret.IsOnTarget())
                GUI.color = ThemeManager.Active.ColorTheme.Warning;
            HudLines.Fill(x - arm, y - line / 2f, arm * 2f, line);
            HudLines.Fill(x - line / 2f, y - arm, line, arm * 2f);
            GUI.color = before;
        }

        // What's outside the box ends up on its nearest edge.
        private static float AcrossBox(Rect box, float turn) => box.x + Mathf.InverseLerp(span.xMin, span.xMax, turn) * box.width;

        private static float DownBox(Rect box, float tilt) => box.yMax - Mathf.InverseLerp(span.yMin, span.yMax, tilt) * box.height;

        /// <summary>At the top and bottom edge: a long one for straight ahead, short ones for 90 and 270 degrees.</summary>
        private static void Notches(Turret turret, Rect box, float line)
        {
            Transform aircraft = turret.GetAttachedUnit().transform;
            Notch(aircraft.forward, 0.16f);
            Notch(aircraft.right, 0.09f);
            Notch(-aircraft.right, 0.09f);

            void Notch(Vector3 direction, float part)
            {
                float turn = Angles(turret, direction).x;
                if (turn < span.xMin || turn > span.xMax)
                    return;
                float x = AcrossBox(box, turn) - line / 2f, length = box.height * part;
                HudLines.Fill(x, box.y, line, length);
                HudLines.Fill(x, box.yMax - length, line, length);
            }
        }

        private static void DrawView(Turret turret, Rect box)
        {
            Camera view = SceneSingleton<CameraStateManager>.i.mainCamera;
            Vector2 See(float x, float y) => Angles(turret, view.ViewportPointToRay(new Vector3(x, y, 0f)).direction);
            // Both sides from the middle, so that one of them can't end up at the far side of the box.
            float middleTurn = See(0.5f, 0.5f).x;
            float left = AcrossBox(box, middleTurn + Mathf.DeltaAngle(middleTurn, See(0f, 0.5f).x));
            float right = AcrossBox(box, middleTurn + Mathf.DeltaAngle(middleTurn, See(1f, 0.5f).x));
            float top = DownBox(box, See(0.5f, 1f).y), bottom = DownBox(box, See(0.5f, 0f).y);
            GUI.color = Color.white;
            // Looking away from all the gun can reach, a line is left on that edge.
            float line = HudLines.Width;
            HudLines.Frame(Rect.MinMaxRect(Mathf.Min(left, box.xMax - line), Mathf.Min(top, box.yMax - line),
                Mathf.Max(right, left + line), Mathf.Max(bottom, top + line)));
        }

        /// <summary>Where the gun's own side knows it to be, which is what the game aims at.</summary>
        private static void DrawTarget(Turret turret, Rect box)
        {
            Unit target = turret.GetTarget();
            if (target == null || turret.GetAttachedUnit().NetworkHQ is not FactionHQ side || !side.TryGetKnownPosition(target, out GlobalPosition known))
                return;
            Vector2 at = Angles(turret, known.ToLocalPosition() - PivotOf(turret).position);
            var centre = new Vector2(AcrossBox(box, at.x), DownBox(box, at.y));
            float half = box.height * 0.04f;
            Matrix4x4 upright = GUI.matrix;
            GUIUtility.RotateAroundPivot(45f, centre);
            GUI.color = CrewLook.Orange;
            HudLines.Frame(new Rect(centre.x - half, centre.y - half, half * 2f, half * 2f));
            GUI.matrix = upright;
        }

        /// <summary>The direction as the gun's mount sees it.</summary>
        private static Vector3 FromMount(Turret turret, Vector3 direction) => (Quaternion.Inverse(turret.transform.parent.rotation) * direction).normalized;

        private static float Turn(Vector3 own) => Mathf.Atan2(own.x, own.z) * Mathf.Rad2Deg;

        private static float Tilt(Vector3 own) => Mathf.Asin(Mathf.Clamp(own.y, -1f, 1f)) * Mathf.Rad2Deg;

        /// <summary>How far right of the middle and how far up.</summary>
        private static Vector2 Angles(Turret turret, Vector3 direction)
        {
            Vector3 own = FromMount(turret, direction);
            return new Vector2(Mathf.DeltaAngle(middle, Turn(own)), Tilt(own));
        }

        private static void Measure(Turret turret)
        {
            gun = turret;
            if (shape != null)
                UnityEngine.Object.Destroy(shape);
            shape = null;

            // A gun that faces the tail would otherwise have its box cut in two.
            middle = turret.HasFiringCone(out Vector3 facing, out _) && CanAim(turret, facing) ? Turn(FromMount(turret, facing)) : 0f;

            const int across = 360 / Step, up = 180 / Step;
            var free = new bool[across, up];
            int left = across, right = -1, low = up, high = -1;
            Quaternion mount = turret.transform.parent.rotation;
            for (int x = 0; x < across; x++)
            {
                for (int y = 0; y < up; y++)
                {
                    Vector3 direction = mount * (Quaternion.Euler(90f - (y + 0.5f) * Step, middle - 180f + (x + 0.5f) * Step, 0f) * Vector3.forward);
                    if (!CanAim(turret, direction))
                        continue;
                    free[x, y] = true;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    low = Math.Min(low, y);
                    high = Math.Max(high, y);
                }
            }
            if (right < 0)
                return;

            span = Rect.MinMaxRect(left * Step - 180f, low * Step - 90f, (right + 1) * Step - 180f, (high + 1) * Step - 90f);
            shape = new Texture2D(right - left + 1, high - low + 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            for (int x = left; x <= right; x++)
            {
                for (int y = low; y <= high; y++)
                    shape.SetPixel(x - left, y - low, free[x, y] ? Free : Blocked);
            }
            shape.Apply();
        }

        /// <summary>The same limits as in the game's Turret.AimTurret.</summary>
        private static bool CanAim(Turret turret, Vector3 direction)
        {
            if (!FiringConeChecker.VectorWithinFiringCones(ConesOf(turret), direction, out _))
                return false;
            Vector3 own = FromMount(turret, direction);
            float lowest = LowestOf(turret), highest = HighestOf(turret);
            // This kind rolls around its own length first, so it can tilt to every side.
            if (Convert.ToInt32(Alignment.GetValue(turret)) == 1)
                return Vector3.Angle(Vector3.forward, own) <= Mathf.Max(highest, -lowest);
            float tilt = Tilt(own);
            return tilt >= lowest && tilt <= highest && Mathf.Abs(Turn(own)) <= turret.GetTraverseRange();
        }
    }
}
