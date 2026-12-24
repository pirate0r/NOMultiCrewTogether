using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using NuclearOption.Effects;
using RoadPathfinding;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Once per map, after the flat terrain picture is up: the heights of the ground, hill shading from them, the game's
    /// roads and the bright towns and airfields of its own map picture, all mixed into one picture for the cockpit map.
    /// Heights come from the game's ground meshes drawn from below once, with the game's own height shader, the way its
    /// TerrainHeightMap bakes heights for grass, but into a texture of ours and over the whole map. If that can't be done,
    /// rays down onto the ground (layer Statics), and if those find nothing, the flat picture stays. The heavy part runs on
    /// a worker thread.
    /// The numbers are this mod's own: light from the north-west, 45 degrees up, slopes
    /// 1.5 times steeper, shading strength 0.9 limited to 0.25 to 1.6, land at 80% brightness; roads cream at half
    /// strength, about 87 m wide; towns where the map picture is brighter than 40% (52% on Inverno), cream at 38%.
    /// </summary>
    internal static class TerrainRelief
    {
        private const float Azimuth = 315f, Altitude = 45f, Exaggerate = 1.5f, Strength = 0.9f, Darkest = 0.25f, Lightest = 1.6f;
        private const float Land = 0.8f, RoadWidth = 87f, RoadStrength = 0.5f, TownStrength = 0.38f, TownBright = 0.40f, TownBrightInverno = 0.52f;
        private static readonly Color32 Cream = new Color32(236, 228, 205, 255);
        private const float TileBright = 1.15f, SnowEdge = 0.03f;
        private static readonly Color Snow = new Color(0.86f, 0.89f, 0.96f, 1f);

        /// <summary>Hole filling passes for gaps in the ground meshes, such as where towns and airfields are cut in.</summary>
        private const int FillPasses = 8;

        /// <summary>Rays cast per frame in the fallback.</summary>
        private const int RaysPerFrame = 65536;

        private static int generation;

        /// <summary>Stops any relief still being made for an earlier map.</summary>
        public static void Cancel() => generation++;

        /// <summary>Starts making the relief picture; calls back on the main thread with it, or never if it can't be made.</summary>
        public static void Start(MapSettings settings, Texture2D colours, int width, int height, Action<Texture2D> done)
        {
            int mine = ++generation;
            Plugin.Instance.StartCoroutine(Run(Make(settings, colours, width, height, done, mine), mine));
        }

        /// <summary>A relief is being made right now.</summary>
        public static bool Running { get; private set; }

        private static IEnumerator Run(IEnumerator make, int mine)
        {
            Running = true;
            try
            {
                yield return make;
            }
            finally
            {
                if (mine == generation)
                    Running = false;
            }
        }

        private static IEnumerator Make(MapSettings settings, Texture2D colours, int width, int height, Action<Texture2D> done, int mine)
        {
            // Called from the game's LevelInfo.ApplyMapSettings, after its MapLoader has loaded the map's scene and while its
            // loading screen is still up, so the heavy main-thread steps run here, before the first yield.
            var clock = Stopwatch.StartNew();
            string name = settings.name;
            Vector2 size = settings.MapSize;
            Color32[]? land = null, water = null, town = null;
            List<Vector2[]>? roads = null;
            string tiles = "no";
            bool tiled = false;
            Exception? failed = null;
            try
            {
                land = TerrainMap.Read(colours, width, height);
                if (settings.OceanBasecolor != null)
                    water = TerrainMap.Read(settings.OceanBasecolor, width, height);
                if (settings.MapImage != null)
                    town = TerrainMap.Read(settings.MapImage, width, height);
                roads = Roads(settings, width, height);
                tiled = Tiles(size, width, height, land, out tiles);
            }
            catch (Exception e)
            {
                failed = e;
            }
            if (failed != null || land == null)
            {
                Plugin.Log.LogWarning($"Terrain relief: {name}, couldn't read the map's pictures, the flat terrain stays: {failed?.Message}");
                yield break;
            }
            long readMs = clock.ElapsedMilliseconds;

            // Heights: the game's meshes first, rays second. One bake: the game has loaded the map's whole scene before it
            // calls LoadMapImage.
            float[]? heights = null;
            string source = "ground meshes";
            int pieces = 0;
            float missingShare = 0f;
            RenderTexture? baked = null;
            MinMax range = default;
            try
            {
                baked = Bake(size, width, height, out range, out pieces);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Terrain relief: {name}, drawing the ground meshes failed: {e.Message}");
            }
            if (baked != null)
            {
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(baked);
                try
                {
                    while (!request.done)
                    {
                        yield return null;
                        if (Gone(settings, mine))
                            yield break;
                    }
                    if (!request.hasError)
                        heights = Unpack(request.GetData<ushort>(), range);
                }
                finally
                {
                    // Also when the mission ends while waiting.
                    baked.Release();
                    Object.Destroy(baked);
                }
                if (heights == null)
                    Plugin.Log.LogWarning($"Terrain relief: {name}, reading back the ground heights failed.");
                else
                    // Only told: the map's scene is whole by now, and cut-outs around towns leave some land empty.
                    missingShare = Missing(heights, water, width, height);
            }
            bool rays = false;
            if (heights == null)
            {
                source = "rays";
                rays = true;
                var cast = new float[width * height];
                yield return Rays(settings, size, width, height, cast, mine);
                if (Gone(settings, mine))
                    yield break;
                heights = cast.All(float.IsNaN) ? null : cast;
            }
            if (heights == null)
            {
                Plugin.Log.LogWarning($"Terrain relief: {name}, no heights found, the flat terrain stays.");
                yield break;
            }
            long heightMs = clock.ElapsedMilliseconds - readMs;

            float townBright = tiled ? TownBrightInverno : TownBright;
            var job = Task.Run(() => Compose(width, height, size, heights, land, water, town, roads!, townBright, !rays));
            while (!job.IsCompleted)
            {
                yield return null;
                if (Gone(settings, mine))
                    yield break;
            }
            if (job.IsFaulted || job.Result.Pixels == null)
            {
                Plugin.Log.LogWarning($"Terrain relief: {name}, making the picture failed: {job.Exception?.GetBaseException().Message}");
                yield break;
            }
            long composeMs = clock.ElapsedMilliseconds - readMs - heightMs;

            // One heavy step a frame.
            var picture = new Texture2D(width, height, TextureFormat.RGBA32, true) { name = colours.name + " (cockpit relief)", wrapMode = TextureWrapMode.Clamp };
            bool kept = false;
            long textureMs = 0;
            try
            {
                var step = Stopwatch.StartNew();
                picture.SetPixels32(job.Result.Pixels);
                picture.Apply(true, false);
                textureMs += step.ElapsedMilliseconds;
                yield return null;
                if (Gone(settings, mine))
                    yield break;
                step.Restart();
                // Compressed: about a sixth of the memory, and the same at cockpit size. It needs sides divisible by 4.
                if (width % 4 == 0 && height % 4 == 0)
                    picture.Compress(true);
                picture.Apply(false, true);
                textureMs += step.ElapsedMilliseconds;
                kept = true;
                done(picture);
            }
            finally
            {
                if (!kept)
                    Object.Destroy(picture);
            }
            Plugin.Log.LogInfo($"Terrain relief: {name}, {width} by {height}, heights from {source}{(rays ? "" : $" ({pieces} pieces, {missingShare * 100f:0}% of the land with no ground drawn)")}{job.Result.Note}, roads {roads!.Count}, ground tiles {tiles}, towns at {townBright:0.00}, " +
                $"pictures {readMs} ms, heights {heightMs} ms over frames, worker {composeMs} ms, texture {textureMs} ms in two frames, format {picture.format}.");
        }

        /// <summary>The map is gone, or another relief started: stop.</summary>
        private static bool Gone(MapSettings settings, int mine) => mine != generation || settings == null;

        /// <summary>The share of land, by the sea picture, where no ground was drawn.</summary>
        private static float Missing(float[] heights, Color32[]? water, int width, int height)
        {
            if (water == null)
                return 0f;
            int land = 0, empty = 0;
            // Either way up, as the worker decides later.
            for (int pass = 0; pass < 2; pass++)
            {
                int l = 0, e = 0;
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        int i = y * width + x;
                        if (water[i].b > water[i].r)
                            continue;
                        l++;
                        if (float.IsNaN(heights[(pass == 0 ? y : height - 1 - y) * width + x]))
                            e++;
                    }
                if (pass == 0 || e < empty)
                {
                    land = l;
                    empty = e;
                }
            }
            return land == 0 ? 0f : (float)empty / land;
        }

        /// <summary>The game's roads as lines in pixels of the picture; none if the map has none.</summary>
        private static List<Vector2[]> Roads(MapSettings settings, int width, int height)
        {
            var lines = new List<Vector2[]>();
            List<Road>? roads = settings.RoadNetwork != null ? settings.RoadNetwork.RoadNetwork?.roads : null;
            if (roads == null)
                return lines;
            Vector2 size = settings.MapSize;
            foreach (Road road in roads)
            {
                if (road?.points == null || road.points.Count < 2)
                    continue;
                lines.Add(road.points.Select(p => new Vector2((p.x / size.x + 0.5f) * width, (p.z / size.y + 0.5f) * height)).ToArray());
            }
            return lines;
        }

        /// <summary>
        /// The game's ground meshes drawn from below with its own height shader into a texture covering the whole map,
        /// as TerrainHeightMap.BakeWindow does for its window. Null if the game's pieces aren't there.
        /// </summary>
        private static RenderTexture? Bake(Vector2 size, int width, int height, out MinMax heightRange, out int pieces)
        {
            heightRange = default;
            pieces = 0;
            TerrainHeightMap map = SceneSingleton<TerrainHeightMap>.i;
            if (map == null)
                return null;
            Shader shader = Traverse.Create(map).Field<Shader>("heightBakeShader").Value;
            if (shader == null)
                return null;
            var ground = new List<(Mesh Mesh, Matrix4x4 Place)>();
            foreach (MeshRenderer renderer in Ground())
                if (renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null)
                    ground.Add((filter.sharedMesh, renderer.transform.localToWorldMatrix));
            pieces = ground.Count;
            heightRange = map.height;
            if (ground.Count == 0)
                return null;

            var texture = new RenderTexture(width, height, 16, RenderTextureFormat.R16) { name = "NOMultiCrew ground heights" };
            texture.Create();
            var material = new Material(shader);
            var props = new MaterialPropertyBlock();
            props.SetVector(Shader.PropertyToID("_Height"), map.height.ToMinInvRange());
            float range = map.height.GetRange();
            if (range <= 0.0001f)
                range = 1f;
            Matrix4x4 view = Matrix4x4.TRS(new GlobalPosition(0f, 0f, 0f).ToLocalPosition(), Quaternion.Euler(90f, 0f, 0f), Vector3.one).inverse;
            Matrix4x4 projection = Matrix4x4.Ortho(-size.x / 2f, size.x / 2f, -size.y / 2f, size.y / 2f, 0f, range);
            using (var cmd = new CommandBuffer { name = "NOMultiCrew ground heights" })
            {
                cmd.SetRenderTarget(texture);
                cmd.ClearRenderTarget(true, true, Color.black, 0f);
                cmd.SetViewProjectionMatrices(view, projection);
                foreach ((Mesh mesh, Matrix4x4 place) in ground)
                    for (int i = 0; i < mesh.subMeshCount; i++)
                        cmd.DrawMesh(mesh, place, material, i, -1, props);
                RenderTexture before = RenderTexture.active;
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active = before;
            }
            Object.Destroy(material);
            return texture;
        }

        /// <summary>The map's ground pieces, as the game's TerrainHeightMap tells them apart (IsTerrain).</summary>
        private static List<MeshRenderer> Ground()
        {
            var ground = new List<MeshRenderer>();
            TerrainHeightMap map = SceneSingleton<TerrainHeightMap>.i;
            if (map == null)
                return ground;
            var isTerrain = AccessTools.MethodDelegate<Func<MeshRenderer, bool>>(AccessTools.Method(typeof(TerrainHeightMap), "IsTerrain"), map);
            foreach (MeshRenderer renderer in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
                if (renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null && isTerrain(renderer))
                    ground.Add(renderer);
            return ground;
        }

        /// <summary>
        /// Inverno's terrain colour map is poor and has no snow, so there the colours come from the ground pieces' own
        /// textures (_tile_basecolor), each placed where its piece lies, 15% brighter, with snow from their _snowmask where
        /// its mean colour is above their _snow_level, with a soft edge. Decided by what
        /// the map has, not its name: used when the pieces' snow masks show snow on at least 1% of the map
        /// and under a fifth of that is white in the terrain colour map. Heartland's colour map has its snow already and
        /// Ignus has no masks, so they keep their colour maps. The snow colour, the edge and the shares are this mod's
        /// numbers; how the game's shader uses the level is a guess. Pieces without a colour texture keep the colour map.
        /// </summary>
        private static bool Tiles(Vector2 size, int width, int height, Color32[] land, out string note)
        {
            int Base = Shader.PropertyToID("_tile_basecolor"), Mask = Shader.PropertyToID("_snowmask"), Level = Shader.PropertyToID("_snow_level");
            var tiled = (Color32[])land.Clone();
            var snowy = new bool[land.Length];
            int used = 0;
            int Offset = Shader.PropertyToID("_offset");
            List<MeshRenderer> pieces = Ground();
            // The tiles' grid, from their _offset (Inverno's 0, 0.25, 0.5, 0.75 make 4 a side): each piece's texture covers its
            // whole tile, even where the mesh is cut away at the coast, so its place comes from _offset, not the mesh's bounds.
            float step = pieces.Select(r => r.sharedMaterial).Where(m => m != null && m.HasColor(Offset))
                .SelectMany(m => new[] { m.GetColor(Offset).r, m.GetColor(Offset).g }).Where(v => v > 0.001f).DefaultIfEmpty(0f).Min();
            foreach (MeshRenderer renderer in pieces)
            {
                Material material = renderer.sharedMaterial;
                if (material == null || !material.HasTexture(Base) || !(material.GetTexture(Base) is Texture colour) || colour == null)
                    continue;
                int startX, startY, fullW, fullH;
                if (step > 0f && material.HasColor(Offset))
                {
                    Color offset = material.GetColor(Offset);
                    if (offset.r >= 1f || offset.g >= 1f)
                        continue;
                    startX = Mathf.RoundToInt(offset.r * width);
                    startY = Mathf.RoundToInt(offset.g * height);
                    fullW = Mathf.Max(1, Mathf.RoundToInt(step * width));
                    fullH = Mathf.Max(1, Mathf.RoundToInt(step * height));
                }
                else
                {
                    Bounds bounds = renderer.bounds;
                    Vector3 low = bounds.min - Datum.originPosition, high = bounds.max - Datum.originPosition;
                    startX = Mathf.RoundToInt((low.x / size.x + 0.5f) * width);
                    startY = Mathf.RoundToInt((low.z / size.y + 0.5f) * height);
                    fullW = Mathf.Max(1, Mathf.RoundToInt((high.x - low.x) / size.x * width));
                    fullH = Mathf.Max(1, Mathf.RoundToInt((high.z - low.z) / size.y * height));
                }
                int x0 = Mathf.Clamp(startX, 0, width), x1 = Mathf.Clamp(startX + fullW, 0, width);
                int y0 = Mathf.Clamp(startY, 0, height), y1 = Mathf.Clamp(startY + fullH, 0, height);
                if (x1 <= x0 || y1 <= y0)
                    continue;
                Color32[] tile = TerrainMap.Read(colour, fullW, fullH);
                Color32[]? snow = material.HasTexture(Mask) && material.GetTexture(Mask) is Texture mask && mask != null ? TerrainMap.ReadStored(mask, fullW, fullH) : null;
                float level = material.HasFloat(Level) ? material.GetFloat(Level) : 0.5f;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        int t = (y - startY) * fullW + (x - startX), i = y * width + x;
                        Color c = (Color)tile[t] * TileBright;
                        c = new Color(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b), 1f);
                        if (snow != null)
                        {
                            float k = Mathf.Clamp01(((snow[t].r + snow[t].g + snow[t].b) / (3f * 255f) - level) / SnowEdge + 0.5f);
                            c = Color.Lerp(c, Snow, k);
                            snowy[i] = k > 0.5f;
                        }
                        tiled[i] = c;
                    }
                used++;
                // Placement check: tiles are placed by their material's _offset.
                if (used <= 4)
                    Plugin.Log.LogInfo($"Terrain relief: ground piece {renderer.name}, material {material.name}, placed at pixels {startX},{startY} size {fullW} by {fullH}, _offset {(material.HasColor("_offset") ? material.GetColor("_offset").ToString() : "none")}, " +
                        $"snow mask {(snow == null ? "none" : $"{material.GetTexture(Mask).name} ({(material.GetTexture(Mask).isDataSRGB ? "sRGB" : "linear")})")}, _snow_level {level:0.00}.");
            }
            int snowCount = 0, white = 0;
            for (int i = 0; i < land.Length; i++)
                if (snowy[i])
                {
                    snowCount++;
                    if (Mathf.Min(land[i].r, land[i].g, land[i].b) > 191)
                        white++;
                }
            bool use = used > 0 && snowCount >= land.Length / 100 && white < snowCount / 5;
            note = used == 0 ? "none" : $"{(use ? "used" : "not used")} ({used} pieces, snow {snowCount * 100f / land.Length:0}% of the map, {(snowCount == 0 ? 0 : white * 100 / snowCount)}% of it white in the colour map)";
            if (use)
                Array.Copy(tiled, land, land.Length);
            return use;
        }

        /// <summary>Heights in metres from the baked texture; NaN where nothing was drawn.</summary>
        private static float[] Unpack(NativeArray<ushort> data, MinMax range)
        {
            var heights = new float[data.Length];
            float span = range.GetRange();
            for (int i = 0; i < heights.Length; i++)
                heights[i] = data[i] == 0 ? float.NaN : range.Min + data[i] / 65535f * span;
            return heights;
        }

        /// <summary>The fallback: a ray straight down at the middle of each pixel, onto layer Statics, a batch each frame.</summary>
        private static IEnumerator Rays(MapSettings settings, Vector2 size, int width, int height, float[] heights, int mine)
        {
            var parameters = new QueryParameters(1 << PhysicsLayers.Statics, false, QueryTriggerInteraction.Ignore, false);
            for (int start = 0; start < heights.Length; start += RaysPerFrame)
            {
                if (Gone(settings, mine))
                    yield break;
                int count = Mathf.Min(RaysPerFrame, heights.Length - start);
                var commands = new NativeArray<RaycastCommand>(count, Allocator.TempJob);
                var hits = new NativeArray<RaycastHit>(count, Allocator.TempJob);
                try
                {
                    float top = Datum.originPosition.y + 10000f;
                    for (int k = 0; k < count; k++)
                    {
                        int i = start + k, x = i % width, y = i / width;
                        Vector3 at = new GlobalPosition(((x + 0.5f) / width - 0.5f) * size.x, 0f, ((y + 0.5f) / height - 0.5f) * size.y).ToLocalPosition();
                        commands[k] = new RaycastCommand(new Vector3(at.x, top, at.z), Vector3.down, parameters, 20000f);
                    }
                    RaycastCommand.ScheduleBatch(commands, hits, 256, 1).Complete();
                    for (int k = 0; k < count; k++)
                        heights[start + k] = hits[k].distance > 0f ? hits[k].point.y - Datum.originPosition.y : float.NaN;
                }
                finally
                {
                    commands.Dispose();
                    hits.Dispose();
                }
                yield return null;
            }
        }

        private struct Result
        {
            public Color32[] Pixels;
            public string Note;
        }

        /// <summary>The worker's part: no Unity calls in here.</summary>
        private static Result Compose(int width, int height, Vector2 size, float[] z, Color32[] land, Color32[]? water, Color32[]? town, List<Vector2[]> roads, float townBright, bool baked)
        {
            int n = width * height;
            var wet = new float[n];
            if (water != null)
                for (int i = 0; i < n; i++)
                    wet[i] = Mathf.Clamp01((water[i].b - water[i].r) / 255f * 8f);

            // The baked rows may come out upside down on some graphics: keep the way round whose empty ground matches the sea.
            // Rays are always the right way up.
            string note = "";
            if (water != null && baked)
            {
                int straight = 0, flipped = 0;
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        bool sea = wet[y * width + x] > 0.5f;
                        if (sea == !(z[y * width + x] > 0f))
                            straight++;
                        if (sea == !(z[(height - 1 - y) * width + x] > 0f))
                            flipped++;
                    }
                if (flipped > straight)
                {
                    var turned = new float[n];
                    for (int y = 0; y < height; y++)
                        Array.Copy(z, (height - 1 - y) * width, turned, y * width, width);
                    z = turned;
                }
                note = $" ({(flipped > straight ? "turned over, " : "")}sea agrees {Math.Max(straight, flipped) * 100f / n:0}%)";
            }

            // Gaps in the ground: filled from their neighbours, and what's left is sea level.
            var next = (float[])z.Clone();
            for (int pass = 0; pass < FillPasses; pass++)
            {
                bool any = false;
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        int i = y * width + x;
                        if (!float.IsNaN(z[i]))
                            continue;
                        float sum = 0f;
                        int count = 0;
                        if (x > 0 && !float.IsNaN(z[i - 1])) { sum += z[i - 1]; count++; }
                        if (x < width - 1 && !float.IsNaN(z[i + 1])) { sum += z[i + 1]; count++; }
                        if (y > 0 && !float.IsNaN(z[i - width])) { sum += z[i - width]; count++; }
                        if (y < height - 1 && !float.IsNaN(z[i + width])) { sum += z[i + width]; count++; }
                        if (count > 1)
                        {
                            next[i] = sum / count;
                            any = true;
                        }
                    }
                Array.Copy(next, z, n);
                if (!any)
                    break;
            }
            for (int i = 0; i < n; i++)
                z[i] = float.IsNaN(z[i]) ? 0f : Mathf.Max(0f, z[i]);

            float east = size.x / width, north = size.y / height;
            float az = Azimuth * Mathf.Deg2Rad, el = Altitude * Mathf.Deg2Rad;
            float lx = Mathf.Sin(az) * Mathf.Cos(el), ly = Mathf.Cos(az) * Mathf.Cos(el), lz = Mathf.Sin(el);

            // Roads, as how much of each pixel they cover.
            var road = new float[n];
            float half = RoadWidth / ((east + north) / 2f) / 2f;
            foreach (Vector2[] line in roads)
                for (int k = 1; k < line.Length; k++)
                    Stroke(road, width, height, line[k - 1], line[k], half);

            var pixels = new Color32[n];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    float dx = (z[y * width + Math.Min(x + 1, width - 1)] - z[y * width + Math.Max(x - 1, 0)]) / ((Math.Min(x + 1, width - 1) - Math.Max(x - 1, 0)) * east);
                    float dy = (z[Math.Min(y + 1, height - 1) * width + x] - z[Math.Max(y - 1, 0) * width + x]) / ((Math.Min(y + 1, height - 1) - Math.Max(y - 1, 0)) * north);
                    float nx = -dx * Exaggerate, ny = -dy * Exaggerate;
                    float lit = (nx * lx + ny * ly + lz) / Mathf.Sqrt(nx * nx + ny * ny + 1f) / lz;
                    float shade = Mathf.Clamp(1f + Strength * (lit - 1f), Darkest, Lightest);
                    Color c = (Color)land[i] * (Land * shade);
                    c = new Color(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b), 1f);
                    if (water != null)
                        c = Color.Lerp(c, water[i], wet[i]);
                    if (town != null)
                    {
                        float bright = (town[i].r + town[i].g + town[i].b) / (3f * 255f);
                        float t = Mathf.Clamp01((bright - townBright) / 0.1f) * (1f - wet[i]);
                        c = Color.Lerp(c, Cream, t * TownStrength);
                    }
                    c = Color.Lerp(c, Cream, road[i] * RoadStrength);
                    Color32 p = c;
                    p.a = 255;
                    pixels[i] = p;
                }
            return new Result { Pixels = pixels, Note = note };
        }

        /// <summary>A soft-edged line from a to b, half wide either side, in pixels.</summary>
        private static void Stroke(float[] cover, int width, int height, Vector2 a, Vector2 b, float half)
        {
            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(a.x, b.x) - half - 1)), x1 = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(a.x, b.x) + half + 1));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(a.y, b.y) - half - 1)), y1 = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(a.y, b.y) + half + 1));
            Vector2 ab = b - a;
            float length = ab.sqrMagnitude;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    float t = length > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / length) : 0f;
                    float d = (p - (a + ab * t)).magnitude;
                    float c = Mathf.Clamp01(half + 0.5f - d);
                    int i = y * width + x;
                    if (c > cover[i])
                        cover[i] = c;
                }
        }
    }
}
