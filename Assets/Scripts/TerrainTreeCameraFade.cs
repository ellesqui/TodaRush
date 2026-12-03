using UnityEngine;

// Fades Terrain-painted trees (prototypes 0-23) that sit between the camera and the player.
// Uses a RUNTIME TerrainData clone only. The original TerrainData and MainMap are never changed.
// Each obstructing tree gets a unique temporary RGB marker in the clone; the TodaTerrainTreeFade
// shader dithers only the tree carrying that marker, using its own fade value.
// Attach to Main Camera (separate component; does not touch CameraOcclusionFade or Cinemachine).
[DisallowMultipleComponent]
public class TerrainTreeCameraFade : MonoBehaviour
{
    public const int SlotCount = 8;              // max simultaneously obstructing trees
    public const int FirstPrototype = 0;         // vegetation prototypes 0-23 only
    public const int LastPrototype = 23;         // prototypes 26-27 (streetlights/poles) excluded

    [Tooltip("Target fade while obstructing. 0.75 leaves ~25% visibility.")]
    public float obstructedFade = 0.75f;
    [Tooltip("Fade units per second (0-1).")]
    public float fadeSpeed = 4f;
    [Tooltip("Extra width added around each tree trunk/canopy, in meters.")]
    public float radiusPadding = 0.5f;
    [Tooltip("Ignore trees this close to the player (their own trees).")]
    public float playerIgnoreRadius = 2.5f;
    [Tooltip("Run the obstruction test every N frames.")]
    public int checkEveryNFrames = 2;
    [Tooltip("Fade prefab per prototype index 0-23 (assign the *_Fade prefabs).")]
    public GameObject[] fadePrototypePrefabs = new GameObject[LastPrototype + 1];

    Terrain terrain;
    TerrainData originalData;
    TerrainData runtimeData;
    TreeInstance[] trees;
    Color32[] originalColors;
    float[] protoRadius;
    float[] protoHeight;

    Color32[] markerColors = new Color32[SlotCount];
    Vector4[] markerVec = new Vector4[SlotCount];
    Vector4[] originalVec = new Vector4[SlotCount];
    float[] slotFade = new float[SlotCount];
    float[] slotTarget = new float[SlotCount];
    int[] slotTree = new int[SlotCount];          // tree index occupying the slot, -1 = free
    bool treesDirty;
    bool active;
    PlayerController player;
    Transform playerT;
    int frame;

    void OnEnable()
    {
        terrain = FindAnyObjectByType<Terrain>();
        if (terrain == null || terrain.terrainData == null) { enabled = false; return; }
        originalData = terrain.terrainData;

        // Runtime clone; swap in fade prefabs for prototypes 0-23 only
        runtimeData = Instantiate(originalData);
        runtimeData.name = originalData.name + "_TreeFadeRuntime";
        var protos = runtimeData.treePrototypes;
        for (int p = FirstPrototype; p <= LastPrototype && p < protos.Length; p++)
        {
            if (p >= fadePrototypePrefabs.Length || fadePrototypePrefabs[p] == null) continue;

            // Validation guard: a fade prefab with missing renderers or null materials is NOT used.
            // The original tree stays visible for that prototype.
            if (!IsValidFadePrefab(p, fadePrototypePrefabs[p])) continue;

            protos[p].prefab = fadePrototypePrefabs[p];
        }
        runtimeData.treePrototypes = protos;

        trees = runtimeData.treeInstances;
        originalColors = new Color32[trees.Length];
        for (int i = 0; i < trees.Length; i++) originalColors[i] = trees[i].color;

        BuildPrototypeBounds(protos);
        PickUniqueMarkers();

        for (int s = 0; s < SlotCount; s++) { slotTree[s] = -1; slotFade[s] = 0f; slotTarget[s] = 0f; }
        terrain.terrainData = runtimeData;
        active = true;
        frame = 0;
    }

    // True when the fade prefab has at least one renderer and every material slot is filled
    bool IsValidFadePrefab(int p, GameObject prefab)
    {
        var rends = prefab.GetComponentsInChildren<Renderer>(true);
        if (rends.Length == 0)
        {
            Debug.LogError("TerrainTreeCameraFade: prototype " + p + " (" + prefab.name + ") has no renderers. Keeping the original tree.");
            return false;
        }

        foreach (var r in rends)
        {
            foreach (var m in r.sharedMaterials)
            {
                if (m == null)
                {
                    Debug.LogError("TerrainTreeCameraFade: prototype " + p + " (" + prefab.name + ") has a missing material on " + r.name + ". Keeping the original tree.");
                    return false;
                }
            }
        }
        return true;
    }

    void OnDisable() { RestoreAll(); }
    void OnDestroy() { RestoreAll(); }

    void BuildPrototypeBounds(TreePrototype[] protos)
    {
        protoRadius = new float[protos.Length];
        protoHeight = new float[protos.Length];
        for (int p = 0; p < protos.Length; p++)
        {
            if (protos[p].prefab == null) continue;
            var inst = Instantiate(protos[p].prefab);
            inst.hideFlags = HideFlags.HideAndDontSave;
            var rends = inst.GetComponentsInChildren<Renderer>(true);
            if (rends.Length > 0)
            {
                var b = rends[0].bounds;
                for (int r = 1; r < rends.Length; r++) b.Encapsulate(rends[r].bounds);
                // bounds are in the prefab's local space because the instance sits at origin
                var local = b.size;
                protoRadius[p] = Mathf.Max(local.x, local.z) * 0.5f;
                protoHeight[p] = local.y;
            }
            DestroyImmediate(inst);
        }
    }

    // Unique marker colors that do not match any painted tree color in the terrain
    void PickUniqueMarkers()
    {
        var painted = new System.Collections.Generic.HashSet<Color32>(new Color32Comparer());
        foreach (var t in trees) painted.Add(t.color);
        int picked = 0;
        for (int r = 255; r >= 0 && picked < SlotCount; r -= 17)
        for (int g = 255; g >= 0 && picked < SlotCount; g -= 17)
        for (int b = 255; b >= 0 && picked < SlotCount; b -= 17)
        {
            var c = new Color32((byte)r, (byte)g, (byte)b, 255);
            if (painted.Contains(c)) continue;
            bool clash = false;
            foreach (var q in painted) if (Mathf.Abs(q.r - c.r) < 2 && Mathf.Abs(q.g - c.g) < 2 && Mathf.Abs(q.b - c.b) < 2) { clash = true; break; }
            if (clash) continue;
            markerColors[picked] = c;
            markerVec[picked] = new Vector4(c.r / 255f, c.g / 255f, c.b / 255f, 1f);
            picked++;
        }
        if (picked < SlotCount) Debug.LogWarning("TerrainTreeCameraFade: only " + picked + " unique markers found");
    }

    void LateUpdate()
    {
        if (!active || runtimeData == null) return;
        if (player == null || playerT == null)
        {
            player = FindAnyObjectByType<PlayerController>();
            if (player == null) return;
            playerT = player.transform;
        }

        frame++;
        if (frame % Mathf.Max(1, checkEveryNFrames) == 0) UpdateObstruction();

        float dt = Time.deltaTime;
        bool anyChange = false;
        for (int s = 0; s < SlotCount; s++)
        {
            if (slotTree[s] < 0 && slotFade[s] <= 0f) continue;
            float before = slotFade[s];
            slotFade[s] = Mathf.MoveTowards(slotFade[s], slotTarget[s], fadeSpeed * dt);
            if (Mathf.Abs(before - slotFade[s]) > 0f) anyChange = true;

            // Restoration complete: give the tree back its original color and free the slot
            if (slotTree[s] >= 0 && slotTarget[s] <= 0f && slotFade[s] <= 0.001f)
            {
                trees[slotTree[s]].color = originalColors[slotTree[s]];
                slotTree[s] = -1;
                slotFade[s] = 0f;
                treesDirty = true;
            }
        }

        // Shader globals: marker, original RGB, fade per slot
        for (int s = 0; s < SlotCount; s++)
        {
            bool used = slotTree[s] >= 0 || slotFade[s] > 0f;
            markerVec[s] = used ? markerVec[s] : Vector4.zero;
        }
        Shader.SetGlobalVectorArray("_TodaTreeMarkerColors", markerVec);
        Shader.SetGlobalVectorArray("_TodaTreeOriginalColors", originalVec);
        Shader.SetGlobalFloatArray("_TodaTreeFades", slotFade);

        if (treesDirty) { runtimeData.SetTreeInstances(trees, false); treesDirty = false; }
    }

    void UpdateObstruction()
    {
        Vector3 camPos = Camera.main != null ? Camera.main.transform.position : transform.position;
        Vector3 playerPos = playerT.position + Vector3.up * 1f;
        Vector3 terrainPos = terrain.transform.position;
        Vector3 size = runtimeData.size;

        // collect obstructing trees, nearest to the player first
        var hits = new System.Collections.Generic.List<(int idx, float d)>();
        for (int i = 0; i < trees.Length; i++)
        {
            int p = trees[i].prototypeIndex;
            if (p < FirstPrototype || p > LastPrototype) continue;
            if (protoHeight[p] <= 0f) continue;

            Vector3 basePos = terrainPos + new Vector3(trees[i].position.x * size.x, trees[i].position.y * size.y, trees[i].position.z * size.z);
            float radius = (protoRadius[p] * trees[i].widthScale) + radiusPadding;
            float height = protoHeight[p] * trees[i].heightScale;
            Vector3 topPos = basePos + Vector3.up * height;

            // fast reject: too far from the camera-player segment
            Vector3 mid = (camPos + playerPos) * 0.5f;
            if (Vector3.Distance(mid, basePos) > Vector3.Distance(camPos, playerPos) * 0.5f + height + radius + 2f) continue;

            float s, t;
            float d = ClosestSegSeg(camPos, playerPos, basePos, topPos, out s, out t);
            if (d > radius) continue;
            if (s < 0.05f || s > 0.95f) continue;                 // obstruction must be between cam and player
            if (Vector3.Distance(basePos, playerPos) < playerIgnoreRadius) continue;
            hits.Add((i, Vector3.Distance(basePos, playerPos)));
        }
        hits.Sort((a, b) => a.d.CompareTo(b.d));

        // mark trees currently in a slot that are still obstructing
        var stillObstructing = new System.Collections.Generic.HashSet<int>();
        int take = Mathf.Min(hits.Count, SlotCount);
        for (int k = 0; k < take; k++) stillObstructing.Add(hits[k].idx);

        // release slots no longer obstructing
        for (int s = 0; s < SlotCount; s++)
        {
            if (slotTree[s] >= 0 && !stillObstructing.Contains(slotTree[s])) slotTarget[s] = 0f;
            else if (slotTree[s] >= 0) slotTarget[s] = obstructedFade;
        }

        // assign free slots to newly obstructing trees
        foreach (var h in hits)
        {
            if (take-- <= 0) break;
            bool already = false;
            for (int s = 0; s < SlotCount; s++) if (slotTree[s] == h.idx) { already = true; break; }
            if (already) continue;

            int free = -1;
            for (int s = 0; s < SlotCount; s++) if (slotTree[s] < 0 && slotFade[s] <= 0f) { free = s; break; }
            if (free < 0) break;

            slotTree[free] = h.idx;
            slotTarget[free] = obstructedFade;
            originalVec[free] = new Vector4(originalColors[h.idx].r / 255f, originalColors[h.idx].g / 255f, originalColors[h.idx].b / 255f, 1f);
            trees[h.idx].color = markerColors[free];
            treesDirty = true;
        }
    }

    void RestoreAll()
    {
        if (!active) { ResetGlobals(); return; }
        active = false;
        if (trees != null && originalColors != null)
            for (int s = 0; s < SlotCount; s++)
                if (slotTree[s] >= 0) { trees[slotTree[s]].color = originalColors[slotTree[s]]; slotTree[s] = -1; }
        if (terrain != null && originalData != null) terrain.terrainData = originalData;
        if (runtimeData != null)
        {
            if (trees != null) runtimeData.SetTreeInstances(trees, false);
            if (Application.isPlaying) Destroy(runtimeData); else DestroyImmediate(runtimeData);
            runtimeData = null;
        }
        ResetGlobals();
    }

    void ResetGlobals()
    {
        for (int s = 0; s < SlotCount; s++) { slotFade[s] = 0f; slotTarget[s] = 0f; markerVec[s] = Vector4.zero; originalVec[s] = Vector4.zero; }
        Shader.SetGlobalVectorArray("_TodaTreeMarkerColors", markerVec);
        Shader.SetGlobalVectorArray("_TodaTreeOriginalColors", originalVec);
        Shader.SetGlobalFloatArray("_TodaTreeFades", slotFade);
    }

    // closest distance between segments P1-Q1 and P2-Q2; s and t are the parameters along each
    static float ClosestSegSeg(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out float s, out float t)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float c = Vector3.Dot(d1, r), b = Vector3.Dot(d1, d2);
        float denom = a * e - b * b;
        s = denom > 1e-6f ? Mathf.Clamp01((b * f - c * e) / denom) : 0f;
        t = (b * s + f) / Mathf.Max(e, 1e-6f);
        if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / Mathf.Max(a, 1e-6f)); }
        else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / Mathf.Max(a, 1e-6f)); }
        return Vector3.Distance(p1 + d1 * s, p2 + d2 * t);
    }

    class Color32Comparer : System.Collections.Generic.IEqualityComparer<Color32>
    {
        public bool Equals(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b;
        public int GetHashCode(Color32 c) => (c.r << 16) | (c.g << 8) | c.b;
    }
}
