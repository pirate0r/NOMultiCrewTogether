using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NOMultiCrewTogether
{
    /// <summary>Back screens: the mouse on the map screen.</summary>
    internal static partial class BackScreens
    {
        /// <summary>Whether the mouse is on a map that takes it now. The crew window asks, to keep the game from getting it too.</summary>
        public static bool MouseOnMap() =>
            mapOn && showing != null && CrewWindow.IsOpen && !DynamicMap.mapMaximized && !CrewWindow.MouseOnWindows && Pointer(out _);

        /// <summary>
        /// The map has the mouse: it's on the map, or a drag that started on it is still held, wherever the cursor is now.
        /// </summary>
        public static bool MapHasMouse() => Dragging() || MouseOnMap();

        /// <summary>The map the drag started on, while the left button stays down.</summary>
        private static Renderer? heldOn;

        private static bool Dragging() =>
            holding && heldOn != null && heldOn.enabled && mapOn && showing != null && CrewWindow.IsOpen && !DynamicMap.mapMaximized
            && Input.GetMouseButton(0);

        /// <summary>Where the mouse's ray meets the plane of the map the drag started on, past its edges too.</summary>
        private static bool DragPoint(out Vector2 on)
        {
            on = default;
            foreach (Camera camera in Cameras())
            {
                if (Meet(heldOn!, MouseRay(camera), out Vector2 at, out float far) && far > 0f)
                {
                    on = at;
                    return true;
                }
            }
            return false;
        }

        /// <summary>Where the mouse is on one of the two maps, from its lower left corner to its upper right, 0 to 1. Worked out once a frame.</summary>
        private static bool Pointer(out Vector2 on)
        {
            if (pointerFrame != Time.frameCount)
            {
                pointerFrame = Time.frameCount;
                pointerOn = false;
                try
                {
                    pointerOn = Find(out pointerAt, out pointerMap);
                }
                catch (Exception e)
                {
                    if (!findFailed)
                        Plugin.Log.LogWarning($"Back screen map: finding the mouse on it failed: {e}");
                    findFailed = true;
                }
            }
            on = pointerAt;
            return pointerOn;
        }

        private static bool findFailed;
        private static Renderer? pointerMap;

        /// <summary>
        /// The cameras the mouse's ray may come from: the cockpit's own while it's on, which draws the screens, then the main
        /// one, which every mouse ray of the game's comes from. It isn't known yet which is right here, so both are tried.
        /// </summary>
        /// <summary>The aircraft's place as the last frame was drawn, which the cameras still show until they are placed again.</summary>
        private static Matrix4x4 drawnAt = Matrix4x4.identity;
        private static Transform? drawnOf;
        private static bool watchingFrames;

        /// <summary>
        /// The mouse's ray from where the camera looked when the last frame was drawn, carried along with the aircraft to
        /// where it is now. The mouse is read before the camera follows the aircraft for this frame, so the camera's own
        /// ray starts a frame's flight behind the screens, metres at speed, and the map seemed to shrink.
        /// </summary>
        private static Ray MouseRay(Camera camera)
        {
            if (!watchingFrames)
            {
                watchingFrames = true;
                UnityEngine.Rendering.RenderPipelineManager.beginContextRendering += (_, __) =>
                {
                    drawnOf = showing != null ? showing.transform : null;
                    if (drawnOf != null)
                        drawnAt = drawnOf.localToWorldMatrix;
                };
            }
            Ray ray = camera.ScreenPointToRay(Input.mousePosition);
            if (showing == null || drawnOf != showing.transform)
                return ray;
            Matrix4x4 carried = showing.transform.localToWorldMatrix * drawnAt.inverse;
            return new Ray(carried.MultiplyPoint3x4(ray.origin), carried.MultiplyVector(ray.direction));
        }

        private static IEnumerable<Camera> Cameras()
        {
            CameraStateManager manager = SceneSingleton<CameraStateManager>.i;
            if (manager == null)
                yield break;
            if (manager.cockpitCamRender != null && manager.cockpitCamRender.enabled)
                yield return manager.cockpitCamRender;
            if (manager.mainCamera != null)
                yield return manager.mainCamera;
        }

        /// <summary>Where a ray meets one map's plane, 0 to 1 from its lower left corner, and how far along the ray; false if it never does.</summary>
        private static bool Meet(Renderer shown, Ray ray, out Vector2 at, out float far)
        {
            at = default;
            far = 0f;
            if (shown == null || !(shown.GetComponent<MeshFilter>() is MeshFilter filter) || filter.sharedMesh == null)
                return false;
            if (!cornersOf.TryGetValue(shown, out Vector3[] corners))
                cornersOf[shown] = corners = filter.sharedMesh.vertices;
            Vector3 from = shown.transform.TransformPoint(corners[0]);
            Vector3 right = shown.transform.TransformPoint(corners[1]) - from, up = shown.transform.TransformPoint(corners[3]) - from;
            Vector3 normal = Vector3.Cross(right, up);
            float towards = Vector3.Dot(normal, ray.direction);
            if (Mathf.Abs(towards) < 1e-6f)
                return false;
            far = Vector3.Dot(normal, from - ray.origin) / towards;
            Vector3 hit = ray.GetPoint(far) - from;
            at = new Vector2(Vector3.Dot(hit, right) / right.sqrMagnitude, Vector3.Dot(hit, up) / up.sqrMagnitude);
            return true;
        }

        private static bool Find(out Vector2 on, out Renderer? map)
        {
            on = default;
            map = null;
            foreach (Camera camera in Cameras())
            {
                Ray ray = MouseRay(camera);
                foreach (Renderer shown in maps)
                {
                    if (shown == null || !shown.enabled || !Meet(shown, ray, out Vector2 at, out float far) || far <= 0f)
                        continue;
                    if (at.x < 0f || at.x > 1f || at.y < 0f || at.y > 1f)
                        continue;
                    on = at;
                    map = shown;
                    return true;
                }
            }
            return false;
        }

        /// <summary>How many metres the picture shows across and up.</summary>
        private static Vector2 Shown => new Vector2(across, across * ChartHeight / ChartWidth);

        private static void Mouse()
        {
            if (!Input.GetMouseButton(0))
                holding = false;
            if (Dragging())
            {
                if (DragPoint(out Vector2 dragged) && dragged != held)
                {
                    moved -= Vector2.Scale(dragged - held, Shown);
                    held = dragged;
                    chartDrawn = 0f;
                    if (span > 0f)
                        moved = Vector2.ClampMagnitude(moved, span);
                }
                return;
            }
            if (!MouseOnMap() || !Pointer(out Vector2 on))
            {
                holding = false;
                return;
            }
            float wheel = Input.mouseScrollDelta.y;
            if (wheel != 0f)
            {
                // The place under the mouse stays under it.
                Vector2 under = moved + Vector2.Scale(on - new Vector2(0.5f, 0.5f), Shown);
                across = Mathf.Clamp(across * Mathf.Pow(WheelStep, wheel), ChartNarrowest, Mathf.Max(ChartAcross, span));
                moved = under - Vector2.Scale(on - new Vector2(0.5f, 0.5f), Shown);
                chartDrawn = 0f;
            }
            if (Input.GetMouseButtonDown(0))
            {
                holding = true;
                held = on;
                heldOn = pointerMap;
            }
            else if (holding && on != held)
            {
                moved -= Vector2.Scale(on - held, Shown);
                held = on;
                chartDrawn = 0f;
            }
            if (span > 0f)
                moved = Vector2.ClampMagnitude(moved, span);
        }
    }
}
