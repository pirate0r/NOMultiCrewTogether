using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>Hammerheads, on the PCs of the crew: one that appears inside the aircraft that dropped it passes through it until it is clear.</summary>
    internal static partial class CrewDrones
    {
        /// <summary>
        /// One with a player in it is placed by the host and flown by that player's PC, and each PC sees the other aircraft
        /// a moment late. So one can appear inside the aircraft that dropped it, and they pass through each other until
        /// the bay doors could close without touching it. From then on they collide as the game has it. Taking one from the AI places it anew as well.
        /// </summary>
        public static void LetPass(Aircraft home, Crew now, Crew? before)
        {
            if (before == null || before.AircraftId != now.AircraftId)
                return;
            foreach ((uint unit, uint pilot) in now.Drones)
            {
                if (pilot != 0 && before.DronePilot(unit) != pilot && CrewRules.TryGetAircraft(unit, out Aircraft drone))
                {
                    int index = before.MountOf(pilot);
                    List<MountedUnit> mounts = MountsOf(home);
                    Plugin.Instance.StartCoroutine(PassThrough(home, drone, index >= 0 && index < mounts.Count ? mounts[index]
                        // Nobody sat in it when it was dropped, so this PC doesn't know which one it was.
                        : mounts.Where(m => m != null).OrderBy(m => (m.transform.position - drone.transform.position).sqrMagnitude).FirstOrDefault()));
                }
            }
        }

        private static IEnumerator PassThrough(Aircraft home, Aircraft drone, MountedUnit? mount)
        {
            Collider[] own = CollidersOf(home);
            Collider[] dropped = CollidersOf(drone);
            MeshFilter[] hull = On<MeshFilter>(home);
            MeshFilter[] shape = On<MeshFilter>(drone);
            BayDoor[] doors = mount == null || HardpointOf(mount) is not Hardpoint hardpoint ? Array.Empty<BayDoor>() : hardpoint.bayDoors.Where(d => d != null).ToArray();
            if (IsClear(home, hull, shape, doors))
                yield break;
            Collide(own, dropped, false);
            while (home != null && drone != null && !IsClear(home, hull, shape, doors))
                yield return null;
            Collide(own, dropped, true);
        }

        /// <summary>The bay doors could close without touching it. Without doors, it's nowhere near the other aircraft.</summary>
        private static bool IsClear(Aircraft home, MeshFilter[] hull, MeshFilter[] shape, BayDoor[] doors)
        {
            Bounds[] parts = shape.Select(p => Around(home, Corners(p))).Where(b => b.size != Vector3.zero).ToArray();
            Bounds[] swept = doors.Select(d => Around(home, Sweep(d))).Where(b => b.size != Vector3.zero).ToArray();
            if (swept.Length == 0)
                swept = new[] { Around(home, hull.SelectMany(Corners)) };
            return !parts.Any(p => swept.Any(p.Intersects));
        }

        /// <summary>Where a door is when it's shut and when it's open, turned as the game turns it.</summary>
        private static IEnumerable<Vector3> Sweep(BayDoor door)
        {
            Transform hinge = door.transform;
            Vector3 turned = hinge.localEulerAngles;
            foreach (Vector3 corner in door.GetComponentsInChildren<MeshFilter>(true).SelectMany(Corners))
            {
                Vector3 at = Vector3.Scale(hinge.localScale, hinge.InverseTransformPoint(corner));
                foreach (float angle in new[] { 0f, HingeAngle(door) })
                {
                    Vector3 point = hinge.localPosition + Quaternion.Euler(turned.x, turned.y, angle) * at;
                    yield return hinge.parent == null ? point : hinge.parent.TransformPoint(point);
                }
            }
        }

        private static Bounds Around(Aircraft home, IEnumerable<Vector3> corners)
        {
            Bounds? all = null;
            foreach (Vector3 corner in corners)
            {
                Vector3 point = home.transform.InverseTransformPoint(corner);
                Bounds box = all ?? new Bounds(point, Vector3.zero);
                box.Encapsulate(point);
                all = box;
            }
            return all ?? default;
        }

        private static IEnumerable<Vector3> Corners(MeshFilter part)
        {
            if (part == null || part.sharedMesh == null)
                yield break;
            Bounds box = part.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
                yield return part.transform.TransformPoint(box.center + Vector3.Scale(box.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)));
        }

        /// <summary>By part, because the parts of an aircraft that's simulated here aren't attached to it.</summary>
        private static T[] On<T>(Aircraft aircraft) where T : Component =>
            aircraft.partLookup.Where(p => p != null).SelectMany(p => p.GetComponentsInChildren<T>())
                .Concat(aircraft.GetComponentsInChildren<T>()).Distinct().ToArray();

        private static Collider[] CollidersOf(Aircraft aircraft) =>
            aircraft.partLookup.Where(p => p != null).SelectMany(p => p.GetComponentsInChildren<Collider>(true))
                .Concat(aircraft.GetComponentsInChildren<Collider>(true)).Where(c => !c.isTrigger).Distinct().ToArray();

        private static void Collide(Collider[] some, Collider[] others, bool on)
        {
            foreach (Collider one in some.Where(c => c != null))
            {
                foreach (Collider other in others.Where(c => c != null))
                    Physics.IgnoreCollision(one, other, !on);
            }
        }
    }
}
