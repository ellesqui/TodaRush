using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// Fades scene objects that stand between the camera and the player.
// Works on regular GameObjects (buildings, props, roads, etc.) without colliders.
// Attach to: Main Camera
public class CameraOcclusionFade : MonoBehaviour
{
    public Transform player;                       // drag the Player here
    public Camera cam;                             // drag the Main Camera here
    public float checkEvery = 0.1f;                // seconds between obstruction checks
    public float maxDistance = 60f;                // skip objects farther than this from both camera and player
    public float obstructAlpha = 0.25f;            // how see-through a blocking object becomes
    public float fadeSpeed = 4f;                   // how fast it fades in and out

    // One item per renderer that can fade
    class FadeItem
    {
        public Renderer rend;
        public Material[] originals;               // the normal materials (never changed)
        public Material[] copies;                  // transparent copies, made once, only when needed
        public string[] colorProps;                // per material: "_BaseColor", "baseColorFactor", "_Color", or null (not fadable)
        public Color[] originalColors;             // per material original base color
        public bool blocking;                      // true while between the camera and the player
        public float alpha = 1f;                   // 1 = normal, lower = faded
        public bool usingCopies;                   // true while the copies are assigned

        // Property-block path (materials with _CameraFade and no _Surface). No material copies are made.
        public bool usesBlock;                     // true for dithered _CameraFade renderers
        public MaterialPropertyBlock block;        // holds the renderer's property block while we work on it
        public float baseFade = 1f;                // _CameraFade value the renderer had before we touched it (usually 1)
    }

    List<FadeItem> items = new List<FadeItem>();
    float timer;

    void Start()
    {
        HashSet<Renderer> seen = new HashSet<Renderer>();   // avoids registering a renderer twice

        // One-time scan of every object in the active scene (not every frame)
        foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects())
        {
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (IsEligible(r) && seen.Add(r)) AddItem(r);
            }
        }

        // Force include: objects tagged CameraFade
        foreach (GameObject obj in GameObject.FindGameObjectsWithTag("CameraFade"))
        {
            foreach (Renderer r in obj.GetComponentsInChildren<Renderer>(true))
            {
                if (IsEligible(r) && seen.Add(r)) AddItem(r);
            }
        }

        Debug.Log("[CameraOcclusionFade] registered " + items.Count + " renderers");
    }

    // Only normal 3D meshes can fade. Skips the player, camera, UI, terrain, and other systems.
    bool IsEligible(Renderer r)
    {
        if (!(r is MeshRenderer || r is SkinnedMeshRenderer)) return false;
        Transform t = r.transform;
        while (t != null)
        {
            string n = t.name;
            if (n == "Player" || n == "Main Camera" || n == "PlayerCameraRig" || n == "Canvas" ||
                n == "EventSystem" || n == "FullMapCamera" || n == "MinimapWorld_Redesign" ||
                n == "Terrain_Main_Redesign" || n == "GlowGlobalVolume" || n == "Directional Light" ||
                n == "GameManager" || n == "MenuManager" || n == "AudioManager" ||
                n == "Puddle" || n == "RainWeather" || n.StartsWith("Lane_Stripe"))
            {
                return false;
            }
            t = t.parent;
        }
        return true;
    }

    void AddItem(Renderer r)
    {
        FadeItem item = new FadeItem();
        item.rend = r;
        item.originals = r.sharedMaterials;
        int n = item.originals.Length;

        // Property-block path: every real material has _CameraFade and none uses _Surface.
        // Mixed renderers (some slots with _Surface) are not handled here and are skipped.
        if (IsCameraFadeOnly(item.originals))
        {
            item.usesBlock = true;
            item.block = new MaterialPropertyBlock();
            r.GetPropertyBlock(item.block);                                   // keep existing block values
            item.baseFade = item.block.HasFloat("_CameraFade") ? item.block.GetFloat("_CameraFade") : 1f;
            items.Add(item);
            return;
        }

        item.copies = new Material[n];
        item.colorProps = new string[n];
        item.originalColors = new Color[n];

        bool anyFadable = false;
        for (int i = 0; i < n; i++)
        {
            Material m = item.originals[i];
            if (m == null) continue;
            // A material can fade only if it has a transparency switch and a known color property
            if (m.HasProperty("_Surface"))
            {
                item.colorProps[i] = GetColorProp(m);
            }
            if (item.colorProps[i] != null) anyFadable = true;
        }

        // Renderers with no fadable material are not registered
        if (!anyFadable)
        {
            Material first = n > 0 ? item.originals[0] : null;
            Debug.Log("[CameraOcclusionFade] cannot fade: " + r.name + " shader=" + (first != null ? first.shader.name : "none"));
            return;
        }
        items.Add(item);
    }

    // True when every non-null material has _CameraFade and none has _Surface
    bool IsCameraFadeOnly(Material[] mats)
    {
        bool any = false;
        foreach (Material m in mats)
        {
            if (m == null) continue;
            if (m.HasProperty("_Surface")) return false;
            if (!m.HasProperty("_CameraFade")) return false;
            any = true;
        }
        return any;
    }

    // Returns the color property name this material uses, or null
    string GetColorProp(Material m)
    {
        if (m.HasProperty("_BaseColor")) return "_BaseColor";            // URP Lit
        if (m.HasProperty("baseColorFactor")) return "baseColorFactor";  // glTF Shader Graph
        if (m.HasProperty("_Color")) return "_Color";
        return null;
    }

    void Update()
    {
        if (player == null || cam == null) return;

        // Check obstructions only every checkEvery seconds
        timer -= Time.deltaTime;
        if (timer <= 0f)
        {
            timer = checkEvery;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                if (items[i].rend == null) { items.RemoveAt(i); continue; }   // destroyed object
                items[i].blocking = items[i].rend.enabled && IsBlocking(items[i].rend);
            }
        }

        foreach (FadeItem item in items)
        {
            UpdateFade(item);
        }
    }

    // True if the object sits between the camera and the player (finite segment)
    bool IsBlocking(Renderer rend)
    {
        Bounds b = rend.bounds;

        // Distance filter uses the NEAREST part of the bounds, not its center
        float maxSq = maxDistance * maxDistance;
        if (b.SqrDistance(cam.transform.position) > maxSq && b.SqrDistance(player.position) > maxSq) return false;

        Vector3 from = cam.transform.position;
        Vector3 to = player.position + Vector3.up;     // aim at the upper body
        Vector3 segment = to - from;
        float total = segment.magnitude;
        if (total < 0.01f) return false;

        Ray ray = new Ray(from, segment / total);
        float hitDistance;
        if (!b.IntersectRay(ray, out hitDistance)) return false;

        // Count it if the hit is between the camera and the player (ignores the last 1m before the player)
        return hitDistance < total - 1f;
    }

    void UpdateFade(FadeItem item)
    {
        if (item.usesBlock)
        {
            UpdateBlockFade(item);
            return;
        }

        float wanted = item.blocking ? obstructAlpha : 1f;
        if (item.alpha == wanted && (wanted == 1f) != item.usingCopies) return;
        if (item.alpha == wanted && wanted == 1f) return;

        item.alpha = Mathf.MoveTowards(item.alpha, wanted, fadeSpeed * Time.deltaTime);

        if (item.alpha < 1f)
        {
            if (!item.usingCopies) StartFading(item);
            ApplyAlpha(item);
        }
        else if (item.usingCopies)
        {
            // Fully visible again: put the original materials back
            item.rend.sharedMaterials = item.originals;
            item.usingCopies = false;
        }
    }

    // Dithered fade through MaterialPropertyBlock: sets _CameraFade = baseFade * alpha.
    // Existing block values are read first and kept; only _CameraFade is changed.
    void UpdateBlockFade(FadeItem item)
    {
        float wanted = item.blocking ? obstructAlpha : 1f;
        if (item.alpha == wanted) return;

        item.alpha = Mathf.MoveTowards(item.alpha, wanted, fadeSpeed * Time.deltaTime);

        item.rend.GetPropertyBlock(item.block);                              // re-read so other values stay current
        item.block.SetFloat("_CameraFade", item.baseFade * item.alpha);     // back to baseFade when fully visible
        item.rend.SetPropertyBlock(item.block);
    }

    // Makes the transparent copies (only once per material) and assigns them
    void StartFading(FadeItem item)
    {
        Material[] mats = new Material[item.originals.Length];
        for (int i = 0; i < mats.Length; i++)
        {
            Material orig = item.originals[i];
            if (orig == null || item.colorProps[i] == null)
            {
                mats[i] = orig;                        // not fadable: keep the original
                continue;
            }

            if (item.copies[i] == null)
            {
                Material copy = new Material(orig);     // copy, original asset stays unchanged
                MakeTransparent(copy);
                item.copies[i] = copy;
                item.originalColors[i] = orig.GetColor(item.colorProps[i]);
            }
            mats[i] = item.copies[i];
        }
        item.rend.sharedMaterials = mats;
        item.usingCopies = true;
    }

    // Turns a copy into a transparent material (URP Lit and glTF Shader Graph use these names)
    void MakeTransparent(Material m)
    {
        m.SetFloat("_Surface", 1f);                                     // 1 = Transparent
        if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
        if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", 5f);     // SrcAlpha
        if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", 10f);    // OneMinusSrcAlpha
        if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = 3000;
    }

    // Sets each copy's alpha, keeping its original color and original alpha
    void ApplyAlpha(FadeItem item)
    {
        for (int i = 0; i < item.copies.Length; i++)
        {
            Material copy = item.copies[i];
            string prop = item.colorProps[i];
            if (copy == null || prop == null) continue;

            Color c = item.originalColors[i];
            c.a = item.originalColors[i].a * item.alpha;
            copy.SetColor(prop, c);
        }
    }
}
