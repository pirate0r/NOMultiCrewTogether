using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The Tarantula's, Vortex's and Brawler's throttles have the Cricket's handle about 1.6 times as big. Each is drawn as a copy at 0.62 of the size, shrunk toward the handle's middle, so the handle stays
    /// where it is and the stem's foot lifts. The game's own lever is hidden, not changed, so it still moves, and the copy
    /// moves with it. The hand grips for these three are set for the smaller handles.
    /// </summary>
    internal static class ThrottleSize
    {
        private static readonly string[] Planes = { "QuadVTOL1", "SmallFighter1", "CAS1" };
        private const float Size = 0.62f;
        private static readonly Dictionary<MeshRenderer, GameObject> copies = new Dictionary<MeshRenderer, GameObject>();

        public static void Update()
        {
            foreach (MeshRenderer gone in copies.Keys.Where(r => r == null || copies[r] == null).ToList())
                copies.Remove(gone);
            // The game hides cockpit parts in outside views by turning their renderers off: the copy follows.
            foreach (var pair in copies)
                if (pair.Value.GetComponent<MeshRenderer>() is MeshRenderer drawn)
                    drawn.enabled = pair.Key.enabled;
            foreach (var control in HandsOnControls.Seen())
            {
                if (control.Stick || control.Part == null || !Planes.Any(p => string.Equals(p, control.Aircraft, System.StringComparison.OrdinalIgnoreCase)))
                    continue;
                var looks = control.Looks.OfType<MeshRenderer>()
                    .Where(r => r != null && !copies.ContainsKey(r) && r.GetComponent<MeshFilter>()?.sharedMesh != null).ToList();
                if (looks.Count == 0)
                    continue;
                // One point for all of the lever's meshes, from its biggest, so a lever of several meshes stays together.
                MeshRenderer biggest = looks.OrderByDescending(r => r.bounds.size.sqrMagnitude).First();
                Vector3 handle = HandleOf(biggest, control.Part);
                foreach (MeshRenderer look in looks)
                    copies[look] = Copy(look, look.GetComponent<MeshFilter>(), look.transform.InverseTransformPoint(handle));
            }
        }

        /// <summary>The handle's middle, in the world: the middle of the mesh's top third along its longest side, away from the pivot.</summary>
        private static Vector3 HandleOf(MeshRenderer look, Transform part)
        {
            Bounds box = look.GetComponent<MeshFilter>().sharedMesh.bounds;
            Vector3 size = box.size;
            int along = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            Vector3 pivot = look.transform.InverseTransformPoint(part.position);
            float top = pivot[along] < box.center[along] ? box.max[along] : box.min[along];
            Vector3 middle = box.center;
            middle[along] = top + (box.center[along] - top) / 3f;
            return look.transform.TransformPoint(middle);
        }

        /// <param name="middle">The point it shrinks toward, in the mesh's own space.</param>
        private static GameObject Copy(MeshRenderer look, MeshFilter filter, Vector3 middle)
        {
            var copy = new GameObject(look.name + " (Cricket size)") { layer = look.gameObject.layer };
            copy.transform.SetParent(look.transform, false);
            copy.transform.localPosition = middle * (1f - Size);
            copy.transform.localRotation = Quaternion.identity;
            copy.transform.localScale = Vector3.one * Size;
            copy.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            var drawn = copy.AddComponent<MeshRenderer>();
            drawn.sharedMaterials = look.sharedMaterials;
            drawn.shadowCastingMode = look.shadowCastingMode;
            drawn.receiveShadows = look.receiveShadows;
            // Still enabled, so the hands code still sees the lever as shown.
            look.forceRenderingOff = true;
            Plugin.Log.LogInfo($"Throttle size: {look.name} drawn at {Size} of its size, about its handle ({filter.sharedMesh.name}).");
            return copy;
        }
    }
}
