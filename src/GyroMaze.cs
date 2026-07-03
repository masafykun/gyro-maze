using System.Collections.Generic;
using UnityEngine;

// GYRO MAZE — a neon tilt-labyrinth. You TILT the whole board (one input: lean it) and GRAVITY
// rolls a heavy chrome marble down a serpentine corridor to the glowing GOAL vault while a clock
// ticks. Reach the vault to crack it open, bank a big TIME SURGE, and drop onto a fresh, harder
// board — endlessly. Fall into a black hazard pit and you respawn at the board's start (combo &
// a little time lost). Only the clock can truly end the run. Authentic Brio-labyrinth feel: the
// marble has real rolling inertia, so you anticipate and feather the tilt.
//
// This studio's identity for the tilt-maze family (built fresh, first of its kind here):
//   * PIP CHAIN: glowing pips are strung down the ideal line — grabbing them in an unbroken chain
//     climbs a rising pentatonic run and a combo multiplier (the addictive audio hook).
//   * CLEAN VAULT + TIME SURGE: roll into the GOAL to crack the vault — burst, big time refill
//     scaled by how fast you got there, and a PERFECT VAULT bonus if you swept every pip.
//   * FEVER GYRO: a streak of clean vaults with no falls ignites FEVER — score x2, the board and
//     marble bloom gold — and it dies the instant you drop into a pit. Pure risk / reward.
//
// 100% code-generated so it renders reliably in WebGL with engine-code stripping disabled:
//   NO Rigidbody / NO colliders anywhere. The marble is pure Transform-driven; gravity is the real
//   world-down projected onto the tilted board plane, and every collision is arithmetic (circle vs
//   axis-aligned wall segment; circle vs hole/pip). The default scene camera/light are stripped and
//   rebuilt so we never double-light. Juice supplies strip-safe FX/BGM.
public class GyroMaze : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        Application.runInBackground = true;
        var go = new GameObject("__GyroMaze");
        go.AddComponent<GyroMaze>();
        DontDestroyOnLoad(go);
    }

    // ---- tuning ----
    const float HX = 8.6f, HZ = 8.6f;      // board half-extents (local XZ)
    const float WT = 0.30f;                // wall half-thickness
    const float MR = 0.46f;                // marble radius
    const float GACCEL = 42f;              // gravity magnitude used for in-plane accel
    const float MAXTILT = 18f * Mathf.Deg2Rad;    // max board tilt (rad)
    const float TILT_LERP = 8.5f;          // how fast the board eases toward target tilt
    const float FRICTION = 1.25f;          // rolling resistance (per sec, exp) -> terminal ~10 u/s
    const float VMAX = 16f;                // speed clamp
    const float RESTITUTION = 0.28f;       // wall bounce
    const float GAPW = 2.9f;               // turn-passage width
    const float HOLE_R = 0.92f;            // hazard pit radius
    const float GOAL_R = 1.15f;            // goal vault radius
    const float PIP_R = 0.55f;             // pip grab radius
    const float TIME_START = 26f;
    const float TIME_CAP = 32f;
    const float MAX_DT = 0.04f;

    // pentatonic run for the pip chain (C major pentatonic, ascending)
    static readonly float[] PENTA = { 523.25f, 587.33f, 659.25f, 783.99f, 880f, 1046.5f, 1174.66f, 1318.5f, 1568f };

    enum State { Play, Fall, Vault, Over }
    State state = State.Play;

    // ---------------------------------------------------------------- entities
    class Wall { public float x1, z1, x2, z2; }       // axis-aligned segment (centerline)
    class Hole { public float x, z, r; public bool goal; public Transform tr; public Material rim; }
    class Pip  { public float x, z; public bool taken; public Transform tr; public Material mat; }

    readonly List<Wall> walls = new List<Wall>();
    readonly List<Hole> holes = new List<Hole>();
    readonly List<Pip>  pips  = new List<Pip>();
    readonly List<Vector2> waypoints = new List<Vector2>();
    readonly List<Transform> boardKids = new List<Transform>();  // everything to clear between boards

    // ---------------------------------------------------------------- scene refs
    Transform cam; Camera camComp;
    Transform boardRoot;                   // tilts; parent of walls/holes/pips/marble
    Transform marblePos, marbleMesh;       // pos node (localPos on plane) + spinning mesh
    Material marbleMat, glowRingMat, goalCoreMat;
    Transform glowRing;                    // soft disc under marble
    Light sun;
    TextMesh hudScore, hudBest, hudBoard, comboText, banner, dbg, hint;
    Transform timeBarFill, timeBarBG, feverTint;
    Material timeFillMat;

    // ---------------------------------------------------------------- run state
    float bx, bz, vx, vz;                  // marble board-local position + velocity
    float pitch, roll;                     // current board tilt (rad); target from input
    int   board = 1;
    int   score, best, comboC, comboMax;
    float mult = 1f;
    float timeLeft = TIME_START;
    float boardTime;                       // seconds spent on current board (for surge bonus)
    int   pipsOnBoard, pipsGot;
    int   cleanChain; bool fellThisBoard;
    bool  fever; float feverFlash;
    float animT; Vector3 fallSpin;
    Vector2 startPos, goalPos;
    int   rowsCur;

    // input
    Vector2 tiltTarget;                    // -1..1 desired tilt (x,z)
    bool ptrDown, ptrWasDown; Vector2 ptrOrigin;
    bool attract = true; float attractCd; int wpIdx;

    // camera / hud
    Vector3 camVel; float halfH = 6f, halfW = 9f, hudScale = 1f;
    const float FOV = 46f;
    bool showDbg; float fps; float bannerTimer, overTimer, perfectTimer;
    System.Random rng = new System.Random(12345);

    // ===================================================================== boot
    void Start()
    {
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
        foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) Destroy(l.gameObject);
        foreach (var mr in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            if (mr.gameObject.name == "Cube" || mr.gameObject.name == "Sphere") Destroy(mr.gameObject);

        best = PlayerPrefs.GetInt("gyromaze_best", 0);

        BuildEnvironment();
        BuildCamera();
        BuildSky();
        BuildBoardRoot();
        BuildMarble();
        BuildHud();
        NewGame();
    }

    // ===================================================================== materials
    static Material Mat(Color c, float metallic, float smooth, float emi)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
        if (emi > 0f && m.HasProperty("_EmissionColor"))
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", c * emi);
        }
        return m;
    }

    // Full-bright unlit (Sprites/Default is always present; URP/Unlit gets stripped in WebGL).
    static Material MatUnlit(Color c)
    {
        var sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
        var m = new Material(sh) { color = c };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        return m;
    }

    static void NoCollide(GameObject g) { var c = g.GetComponent<Collider>(); if (c) Destroy(c); }

    // ===================================================================== environment
    void BuildEnvironment()
    {
        sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(0.95f, 0.97f, 1f);
        sun.intensity = 1.1f;
        sun.transform.rotation = Quaternion.Euler(52f, -28f, 0f);
        sun.shadows = LightShadows.None;

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor     = new Color(0.30f, 0.40f, 0.62f);
        RenderSettings.ambientEquatorColor = new Color(0.16f, 0.22f, 0.38f);
        RenderSettings.ambientGroundColor  = new Color(0.03f, 0.05f, 0.10f);

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.05f, 0.07f, 0.14f);
        RenderSettings.fogStartDistance = 30f;
        RenderSettings.fogEndDistance = 90f;
    }

    void BuildCamera()
    {
        var cgo = new GameObject("MainCamera");
        cgo.tag = "MainCamera";
        camComp = cgo.AddComponent<Camera>();
        camComp.clearFlags = CameraClearFlags.SolidColor;
        camComp.backgroundColor = new Color(0.04f, 0.05f, 0.11f);
        camComp.fieldOfView = FOV;
        camComp.farClipPlane = 220f;
        cgo.AddComponent<AudioListener>();
        cam = cgo.transform;
        cam.position = new Vector3(0f, 17f, -14f);
        cam.LookAt(new Vector3(0f, 0f, 0.5f));
    }

    void BuildSky()
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
        NoCollide(q); q.name = "Sky";
        var m = MatUnlit(Color.white); m.mainTexture = MakeSkyTex();
        q.GetComponent<Renderer>().sharedMaterial = m;
        q.transform.SetParent(cam, false);
        q.transform.localPosition = new Vector3(0f, 0f, 170f);
        q.transform.localScale = new Vector3(520f, 320f, 1f);
    }

    static Texture2D MakeSkyTex()
    {
        int W = 64, Hh = 256;
        var t = new Texture2D(W, Hh, TextureFormat.RGBA32, false);
        var top = new Color(0.02f, 0.03f, 0.09f);
        var mid = new Color(0.06f, 0.09f, 0.20f);
        var hor = new Color(0.14f, 0.10f, 0.28f);   // faint violet glow low
        for (int y = 0; y < Hh; y++)
        {
            float f = y / (float)(Hh - 1);
            Color c = f < 0.4f ? Color.Lerp(hor, mid, f / 0.4f) : Color.Lerp(mid, top, (f - 0.4f) / 0.6f);
            for (int x = 0; x < W; x++) t.SetPixel(x, y, c);
        }
        t.Apply(); t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Bilinear;
        return t;
    }

    static Texture2D _discTex;
    static Texture2D DiscTex()
    {
        if (_discTex != null) return _discTex;
        int S = 96; var t = new Texture2D(S, S, TextureFormat.RGBA32, false);
        Vector2 c = new Vector2(S * 0.5f, S * 0.5f);
        for (int y = 0; y < S; y++)
            for (int x = 0; x < S; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), c) / (S * 0.5f);
                float a = Mathf.Clamp01(1f - d);
                a = a * a;
                t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        t.Apply(); t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Bilinear;
        _discTex = t; return t;
    }

    // ===================================================================== board root + marble
    void BuildBoardRoot()
    {
        boardRoot = new GameObject("Board").transform;
        boardRoot.position = Vector3.zero;
    }

    void BuildMarble()
    {
        marblePos = new GameObject("MarblePos").transform;
        marblePos.SetParent(boardRoot, false);

        marbleMesh = GameObject.CreatePrimitive(PrimitiveType.Sphere).transform;
        NoCollide(marbleMesh.gameObject);
        marbleMesh.SetParent(marblePos, false);
        marbleMesh.localScale = Vector3.one * (MR * 2f);
        marbleMat = Mat(new Color(0.85f, 0.90f, 1f), 0.9f, 0.85f, 0.15f);
        marbleMesh.GetComponent<Renderer>().sharedMaterial = marbleMat;

        // soft glow ring on the floor under the marble
        var g = GameObject.CreatePrimitive(PrimitiveType.Quad);
        NoCollide(g); g.name = "GlowRing";
        glowRingMat = MatUnlit(new Color(0.5f, 0.85f, 1f, 0.85f)); glowRingMat.mainTexture = DiscTex();
        g.GetComponent<Renderer>().sharedMaterial = glowRingMat;
        glowRing = g.transform;
        glowRing.SetParent(marblePos, false);
        glowRing.localRotation = Quaternion.Euler(90f, 0f, 0f);
        glowRing.localPosition = new Vector3(0f, -MR + 0.02f, 0f);
        glowRing.localScale = Vector3.one * (MR * 3.6f);
    }

    // ===================================================================== board generation
    void ClearBoard()
    {
        foreach (var t in boardKids) if (t != null) Destroy(t.gameObject);
        boardKids.Clear();
        walls.Clear(); holes.Clear(); pips.Clear(); waypoints.Clear();
    }

    // solid neon floor tile (thin box) under the whole board for depth
    void BuildFloor()
    {
        var f = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(f);
        f.name = "Floor";
        f.transform.SetParent(boardRoot, false);
        f.transform.localScale = new Vector3(HX * 2f + 1.2f, 0.5f, HZ * 2f + 1.2f);
        f.transform.localPosition = new Vector3(0f, -0.25f - MR, 0f);
        f.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.09f, 0.13f, 0.22f), 0.1f, 0.35f, 0.0f);
        boardKids.Add(f.transform);

        // subtle grid inlay lines (unlit thin quads) for readability
        var gridMat = MatUnlit(new Color(0.16f, 0.34f, 0.5f, 0.5f));
        int lines = 8;
        for (int i = 1; i < lines; i++)
        {
            float u = Mathf.Lerp(-HX, HX, i / (float)lines);
            AddInlay(new Vector3(u, 0.001f - MR + 0.25f, 0f), new Vector3(0.04f, HZ * 2f, 1f), 0f, gridMat);
            float w = Mathf.Lerp(-HZ, HZ, i / (float)lines);
            AddInlay(new Vector3(0f, 0.001f - MR + 0.25f, w), new Vector3(HX * 2f, 0.04f, 1f), 0f, gridMat);
        }
    }

    void AddInlay(Vector3 lp, Vector3 scale, float _, Material m)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(q);
        q.transform.SetParent(boardRoot, false);
        q.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        q.transform.localPosition = lp;
        q.transform.localScale = scale;
        q.GetComponent<Renderer>().sharedMaterial = m;
        boardKids.Add(q.transform);
    }

    void AddWall(float x1, float z1, float x2, float z2, Material m)
    {
        walls.Add(new Wall { x1 = x1, z1 = z1, x2 = x2, z2 = z2 });
        var c = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(c);
        c.transform.SetParent(boardRoot, false);
        bool horiz = Mathf.Abs(x2 - x1) >= Mathf.Abs(z2 - z1);
        float len = Vector2.Distance(new Vector2(x1, z1), new Vector2(x2, z2));
        float cx = (x1 + x2) * 0.5f, cz = (z1 + z2) * 0.5f;
        if (horiz) c.transform.localScale = new Vector3(len + WT * 2f, 0.9f, WT * 2f);
        else       c.transform.localScale = new Vector3(WT * 2f, 0.9f, len + WT * 2f);
        c.transform.localPosition = new Vector3(cx, 0.2f, cz);
        c.GetComponent<Renderer>().sharedMaterial = m;
        boardKids.Add(c.transform);
    }

    Hole AddHole(float x, float z, float r, bool goal)
    {
        var h = new Hole { x = x, z = z, r = r, goal = goal };
        holes.Add(h);
        // dark well (cylinder) sunk into the floor
        var well = GameObject.CreatePrimitive(PrimitiveType.Cylinder); NoCollide(well);
        well.transform.SetParent(boardRoot, false);
        well.transform.localScale = new Vector3(r * 2f, 0.5f, r * 2f);
        well.transform.localPosition = new Vector3(x, -MR - 0.28f, z);
        well.GetComponent<Renderer>().sharedMaterial =
            goal ? Mat(new Color(0.03f, 0.14f, 0.06f), 0.1f, 0.4f, 0f)
                 : Mat(new Color(0.02f, 0.02f, 0.03f), 0.1f, 0.2f, 0f);
        boardKids.Add(well.transform);
        // glowing rim ring
        var rim = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(rim);
        rim.transform.SetParent(boardRoot, false);
        rim.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        rim.transform.localPosition = new Vector3(x, -MR + 0.03f, z);
        rim.transform.localScale = Vector3.one * (r * 2.9f);
        Color rc = goal ? new Color(0.3f, 1f, 0.5f) : new Color(1f, 0.25f, 0.28f);
        h.rim = MatUnlit(rc); h.rim.mainTexture = RingTex();
        rim.GetComponent<Renderer>().sharedMaterial = h.rim;
        h.tr = rim.transform;
        boardKids.Add(rim.transform);
        if (goal)
        {
            // bright core beacon so the goal reads from across the board
            var core = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(core);
            core.transform.SetParent(boardRoot, false);
            core.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            core.transform.localPosition = new Vector3(x, -MR + 0.05f, z);
            core.transform.localScale = Vector3.one * (r * 1.5f);
            goalCoreMat = MatUnlit(new Color(0.55f, 1f, 0.7f, 0.9f)); goalCoreMat.mainTexture = DiscTex();
            core.GetComponent<Renderer>().sharedMaterial = goalCoreMat;
            boardKids.Add(core.transform);
        }
        return h;
    }

    static Texture2D _ringTex;
    static Texture2D RingTex()
    {
        if (_ringTex != null) return _ringTex;
        int S = 96; var t = new Texture2D(S, S, TextureFormat.RGBA32, false);
        Vector2 c = new Vector2(S * 0.5f, S * 0.5f);
        for (int y = 0; y < S; y++)
            for (int x = 0; x < S; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), c) / (S * 0.5f);
                float ring = Mathf.Exp(-((d - 0.82f) * (d - 0.82f)) / 0.012f);
                t.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(ring)));
            }
        t.Apply(); t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Bilinear;
        _ringTex = t; return t;
    }

    void AddPip(float x, float z)
    {
        var p = new Pip { x = x, z = z };
        pips.Add(p);
        var o = GameObject.CreatePrimitive(PrimitiveType.Sphere); NoCollide(o);
        o.transform.SetParent(boardRoot, false);
        o.transform.localScale = Vector3.one * 0.42f;
        o.transform.localPosition = new Vector3(x, 0.15f, z);
        p.mat = Mat(new Color(1f, 0.85f, 0.25f), 0.4f, 0.7f, 1.6f);
        o.GetComponent<Renderer>().sharedMaterial = p.mat;
        p.tr = o.transform;
        boardKids.Add(o.transform);
    }

    // serpentine corridor: horizontal lanes joined at alternating ends, hazards biting the corridor,
    // pips down the safe line, a GOAL vault at the far end of the last lane.
    void GenerateBoard()
    {
        ClearBoard();
        BuildFloor();

        rowsCur = Mathf.Clamp(3 + board, 4, 7);
        int rows = rowsCur;
        float laneH = (HZ * 2f) / rows;

        var wallMat = Mat(new Color(0.18f, 0.55f, 0.95f), 0.25f, 0.6f, 0.7f);
        var holeMat = Mat(new Color(0.7f, 0.2f, 0.25f), 0.2f, 0.4f, 0.4f);  // unused ref kept for clarity

        // outer walls
        AddWall(-HX, HZ, HX, HZ, wallMat);   // top
        AddWall(-HX, -HZ, HX, -HZ, wallMat); // bottom
        AddWall(-HX, -HZ, -HX, HZ, wallMat); // left
        AddWall(HX, -HZ, HX, HZ, wallMat);   // right

        // lane i occupies z in [zTop_i, zBot_i], zTop_0 = HZ (top of screen)
        // dividers between lane i and i+1 at z = HZ - (i+1)*laneH, with a gap on alternating side.
        for (int i = 0; i < rows - 1; i++)
        {
            float zd = HZ - (i + 1) * laneH;
            bool gapRight = (i % 2 == 0);
            if (gapRight)
            {
                // gap on right: wall from left edge to (HX - GAPW)
                AddWall(-HX, zd, HX - GAPW, zd, wallMat);
            }
            else
            {
                AddWall(-HX + GAPW, zd, HX, zd, wallMat);
            }
        }

        // start = lane 0, left end (gap of lane0 is on the right, so travel L->R)
        float zc0 = HZ - laneH * 0.5f;
        startPos = new Vector2(-HX + 1.5f, zc0);

        // goal = last lane, opposite end from where you enter it
        int last = rows - 1;
        // entry side of last lane = gap side of divider between last-1 and last
        bool lastGapRight = ((last - 1) % 2 == 0);
        float goalX = lastGapRight ? (-HX + 1.5f) : (HX - 1.5f);
        float zcLast = HZ - laneH * (last + 0.5f);
        goalPos = new Vector2(goalX, zcLast);
        AddHole(goalX, zcLast, GOAL_R, true);

        // waypoints for the autopilot / ideal line: snake through each lane to its exit gap.
        waypoints.Add(startPos);
        for (int i = 0; i < rows - 1; i++)
        {
            float zc = HZ - laneH * (i + 0.5f);
            float zd = HZ - (i + 1) * laneH;
            bool gapRight = (i % 2 == 0);
            float exitX = gapRight ? (HX - GAPW * 0.5f - 0.2f) : (-HX + GAPW * 0.5f + 0.2f);
            waypoints.Add(new Vector2(exitX, zc));          // roll to the gap end of this lane
            waypoints.Add(new Vector2(exitX, zd - 0.35f));  // drop through the gap into next lane
        }
        waypoints.Add(goalPos);

        // pips: strung along the ideal line between successive waypoints
        for (int w = 0; w < waypoints.Count - 1; w++)
        {
            Vector2 a = waypoints[w], b = waypoints[w + 1];
            float d = Vector2.Distance(a, b);
            int n = Mathf.Max(1, Mathf.RoundToInt(d / 2.4f));
            for (int k = 1; k <= n; k++)
            {
                float f = k / (float)(n + 1);
                Vector2 p = Vector2.Lerp(a, b, f);
                // don't drop a pip on top of the goal
                if (Vector2.Distance(p, goalPos) < GOAL_R + 0.6f) continue;
                AddPip(p.x, p.y);
            }
        }
        pipsOnBoard = pips.Count;
        pipsGot = 0;

        // hazards: bite into each lane offset to one side so a clear line remains on the other.
        int nHoles = Mathf.Clamp(board, 1, 8);
        int placed = 0, guard = 0;
        while (placed < nHoles && guard++ < 200)
        {
            int i = 1 + rng.Next(rows);            // avoid lane 0 (start) mostly; allow last for spice
            if (i > rows - 1) i = rows - 1;
            float zc = HZ - laneH * (i + 0.5f);
            // hazard offset toward one z-edge of the lane, x somewhere across the middle
            float side = (rng.Next(2) == 0) ? 1f : -1f;
            float hz = zc + side * laneH * 0.20f;
            float hxp = Mathf.Lerp(-HX + 2.2f, HX - 2.2f, (float)rng.NextDouble());
            var cand = new Vector2(hxp, hz);
            // keep away from start, goal, gaps, other holes
            if (Vector2.Distance(cand, startPos) < 2.6f) continue;
            if (Vector2.Distance(cand, goalPos) < 2.8f) continue;
            bool bad = false;
            foreach (var h in holes) if (Vector2.Distance(cand, new Vector2(h.x, h.z)) < HOLE_R * 2.6f) { bad = true; break; }
            if (bad) continue;
            // ensure a passable lane still exists on the opposite z-side of the hole
            AddHole(hxp, hz, HOLE_R, false);
            placed++;
        }
    }

    // ===================================================================== HUD
    void BuildHud()
    {
        hudScore = MakeText(TextAnchor.UpperLeft, 34, new Color(1f, 1f, 1f));
        hudBest  = MakeText(TextAnchor.UpperRight, 26, new Color(0.7f, 0.85f, 1f));
        hudBoard = MakeText(TextAnchor.UpperLeft, 22, new Color(0.6f, 0.95f, 0.8f));
        comboText = MakeText(TextAnchor.MiddleCenter, 40, new Color(1f, 0.9f, 0.4f));
        banner   = MakeText(TextAnchor.MiddleCenter, 46, new Color(1f, 1f, 1f));
        hint     = MakeText(TextAnchor.LowerCenter, 22, new Color(0.8f, 0.88f, 1f));
        dbg      = MakeText(TextAnchor.UpperLeft, 16, new Color(0.6f, 1f, 0.7f));
        dbg.gameObject.SetActive(false);

        // TIME bar (a background + fill quad, screen-space via camera child)
        timeBarBG = MakeQuad(new Color(0.1f, 0.12f, 0.2f, 0.85f));
        timeFillMat = MatUnlit(new Color(0.3f, 0.95f, 1f, 0.95f));
        var fill = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(fill);
        fill.name = "TimeFill";
        fill.GetComponent<Renderer>().sharedMaterial = timeFillMat;
        fill.transform.SetParent(cam, false);
        timeBarFill = fill.transform;

        // fever tint (full-screen faint quad)
        var ft = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(ft);
        ft.name = "FeverTint";
        feverTint = ft.transform;
        feverTint.SetParent(cam, false);
        feverTint.localPosition = new Vector3(0f, 0f, 6.2f);
        feverTint.localScale = new Vector3(40f, 26f, 1f);
        var ftm = MatUnlit(new Color(1f, 0.7f, 0.2f, 0f));
        ft.GetComponent<Renderer>().sharedMaterial = ftm;
        feverTintMat = ftm;
    }
    Material feverTintMat;

    TextMesh MakeText(TextAnchor anchor, int size, Color col)
    {
        var go = new GameObject("T_" + anchor);
        go.transform.SetParent(cam, false);
        var tm = go.AddComponent<TextMesh>();
        tm.anchor = anchor; tm.alignment = TextAlignment.Center;
        tm.fontSize = size; tm.characterSize = 0.02f; tm.color = col;
        tm.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (tm.font == null) tm.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        var mr = go.GetComponent<MeshRenderer>();
        mr.sharedMaterial = tm.font != null ? tm.font.material : mr.sharedMaterial;
        return tm;
    }

    Transform MakeQuad(Color c)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(q);
        q.GetComponent<Renderer>().sharedMaterial = MatUnlit(c);
        q.transform.SetParent(cam, false);
        return q.transform;
    }

    // ===================================================================== game flow
    void NewGame()
    {
        board = 1; score = 0; comboC = 0; comboMax = 0; mult = 1f;
        timeLeft = TIME_START; cleanChain = 0; fever = false; fellThisBoard = false;
        rng = new System.Random(9173 + Environment_TickSeed());
        GenerateBoard();
        SpawnMarbleAtStart();
        state = State.Play;
        wpIdx = 1;
        bannerTimer = 0f; overTimer = 0f;
    }

    int Environment_TickSeed()
    {
        // deterministic-ish seed variation without Date/Random ban issues
        return (score * 131 + board * 977 + Mathf.RoundToInt(Time.realtimeSinceStartup * 1000f)) & 0x7fffff;
    }

    void SpawnMarbleAtStart()
    {
        bx = startPos.x; bz = startPos.y; vx = 0f; vz = 0f;
        pitch = 0f; roll = 0f; tiltTarget = Vector2.zero;
        boardTime = 0f;
        marblePos.localPosition = new Vector3(bx, 0f, bz);
        marbleMesh.localPosition = Vector3.zero;
        marbleMesh.localScale = Vector3.one * (MR * 2f);
        wpIdx = 1;
    }

    void NextBoard()
    {
        board++;
        // clean vault -> chain & fever
        if (!fellThisBoard) { cleanChain++; if (cleanChain >= 3) fever = true; }
        else { cleanChain = 0; fever = false; }
        fellThisBoard = false;

        int perfect = (pipsGot >= pipsOnBoard && pipsOnBoard > 0) ? 1 : 0;
        float speedBonus = Mathf.Clamp01(1f - boardTime / 16f);   // faster => bigger surge
        float refill = Mathf.Max(4.5f, 9.5f - board * 0.3f) + speedBonus * 4.5f;
        timeLeft = Mathf.Min(TIME_CAP, timeLeft + refill);

        int vaultScore = Mathf.RoundToInt((120 + Mathf.RoundToInt(speedBonus * 120f)) * mult) * (fever ? 2 : 1);
        int perfScore = perfect == 1 ? Mathf.RoundToInt(150 * mult) * (fever ? 2 : 1) : 0;
        score += vaultScore + perfScore;

        ShowBanner(perfect == 1 ? "PERFECT VAULT" : "VAULT!");
        perfectTimer = perfect == 1 ? 1.2f : 0f;
        Juice.Score(GoalWorld());
        Juice.Shake(0.3f);

        GenerateBoard();
        SpawnMarbleAtStart();
        state = State.Play;
    }

    Vector3 GoalWorld() => boardRoot.TransformPoint(new Vector3(goalPos.x, 0f, goalPos.y));
    Vector3 MarbleWorld() => marblePos != null ? marblePos.position : Vector3.zero;

    void Die(string reason)
    {
        if (state == State.Over) return;
        state = State.Over;
        overTimer = 0f;
        if (score > best) { best = score; PlayerPrefs.SetInt("gyromaze_best", best); PlayerPrefs.Save(); }
        ShowBanner("TIME UP");
        Juice.Lose();
    }

    void FallInHole(Hole h)
    {
        if (h.goal)
        {
            state = State.Vault; animT = 0f;
            return;
        }
        // hazard: lose combo & a little time, respawn at board start
        state = State.Fall; animT = 0f;
        fellThisBoard = true; fever = false;
        comboC = 0; mult = 1f;
        cleanChain = 0;
        timeLeft = Mathf.Max(0f, timeLeft - 2.5f);
        Juice.Hit();
        Juice.Pop(MarbleWorld(), new Color(1f, 0.3f, 0.3f), 14);
    }

    void ShowBanner(string s) { banner.text = s; bannerTimer = 1.1f; }

    // ===================================================================== update
    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, MAX_DT);
        fps = Mathf.Lerp(fps, 1f / Mathf.Max(1e-4f, Time.deltaTime), 0.1f);

        if (Input.GetKeyDown(KeyCode.F1)) { showDbg = !showDbg; dbg.gameObject.SetActive(showDbg); }

        ReadInput();

        if (state == State.Play)
        {
            boardTime += dt;
            timeLeft -= dt;
            if (timeLeft <= 0f) { timeLeft = 0f; Die("time"); }
            else StepMarble(dt);
        }
        else if (state == State.Fall)
        {
            animT += dt;
            marbleMesh.localPosition = new Vector3(0f, -animT * 6f, 0f);
            marbleMesh.localScale = Vector3.one * Mathf.Max(0.05f, (MR * 2f) * (1f - animT * 1.6f));
            marbleMesh.Rotate(fallSpin * dt, Space.Self);
            EaseTilt(dt, Vector2.zero);
            if (animT > 0.55f) SpawnMarbleAtStart();
            if (timeLeft <= 0f) Die("time");
        }
        else if (state == State.Vault)
        {
            animT += dt;
            marbleMesh.localPosition = new Vector3(0f, -animT * 5f, 0f);
            marbleMesh.localScale = Vector3.one * Mathf.Max(0.05f, (MR * 2f) * (1f - animT * 1.5f));
            marbleMesh.Rotate(new Vector3(0f, 900f, 0f) * dt, Space.Self);
            EaseTilt(dt, Vector2.zero);
            if (animT > 0.5f) NextBoard();
        }
        else if (state == State.Over)
        {
            overTimer += dt;
            EaseTilt(dt, Vector2.zero);
            // idle attract auto-restart after a beat
            if (attract && overTimer > 1.6f) NewGame();
        }

        UpdateVisualsAndHud(dt);
    }

    void ReadInput()
    {
        Vector2 t = Vector2.zero;
        bool any = false;

        float kx = 0f, kz = 0f;
        if (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.A)) kx -= 1f;
        if (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.D)) kx += 1f;
        if (Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.W)) kz += 1f;
        if (Input.GetKey(KeyCode.DownArrow) || Input.GetKey(KeyCode.S)) kz -= 1f;
        if (kx != 0f || kz != 0f) { t = new Vector2(kx, kz).normalized; any = true; }

        // pointer / touch virtual stick (drag from press origin)
        ptrWasDown = ptrDown;
        ptrDown = Input.GetMouseButton(0);
        if (Input.GetMouseButtonDown(0)) { ptrOrigin = (Vector2)Input.mousePosition; if (attract && state != State.Over) attract = false; }
        if (ptrDown)
        {
            Vector2 cur = (Vector2)Input.mousePosition;
            Vector2 d = (cur - ptrOrigin) / (Screen.height * 0.16f);
            if (d.sqrMagnitude > 0.02f) { t = Vector2.ClampMagnitude(d, 1f); any = true; }
        }

        if (any)
        {
            if (attract) attract = false;   // human took over
            tiltTarget = t;
        }
        else if (!attract)
        {
            tiltTarget = Vector2.zero;       // release => level the board
        }

        // restart on Over
        if (state == State.Over && !attract)
        {
            if (Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Space) ||
                Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.Return))
                NewGame();
        }
        // reactivate attract only if truly idle handled elsewhere
    }

    // autopilot: PD controller steering the tilt toward the current waypoint
    void AutoSteer()
    {
        if (waypoints.Count == 0) { tiltTarget = Vector2.zero; return; }
        wpIdx = Mathf.Clamp(wpIdx, 1, waypoints.Count - 1);
        Vector2 pos = new Vector2(bx, bz);
        Vector2 tgt = waypoints[wpIdx];
        float reach = (wpIdx == waypoints.Count - 1) ? 0.7f : 1.5f;
        if (Vector2.Distance(pos, tgt) < reach && wpIdx < waypoints.Count - 1) wpIdx++;
        tgt = waypoints[Mathf.Clamp(wpIdx, 1, waypoints.Count - 1)];

        Vector2 vel = new Vector2(vx, vz);
        Vector2 desired = (tgt - pos) * 1.0f - vel * 0.55f;   // PD: pull to target, damp velocity
        // nudge away from nearby hazards
        foreach (var h in holes)
        {
            if (h.goal) continue;
            Vector2 hp = new Vector2(h.x, h.z);
            float d = Vector2.Distance(pos, hp);
            if (d < h.r + 2.0f && d > 0.01f)
                desired += (pos - hp).normalized * (h.r + 2.0f - d) * 1.3f;
        }
        tiltTarget = Vector2.ClampMagnitude(desired * 0.5f, 1f);
    }

    // marble physics on the tilting plane
    void StepMarble(float dt)
    {
        if (attract) AutoSteer();

        // ease board tilt toward target (visual + drives gravity)
        Vector2 tt = tiltTarget;
        float pitchTgt = tt.y * MAXTILT;        // +Z accel when tilt up
        float rollTgt  = -tt.x * MAXTILT;       // +X accel when tilt right (sign resolved by board.up)
        pitch = Mathf.Lerp(pitch, pitchTgt, 1f - Mathf.Exp(-TILT_LERP * dt));
        roll  = Mathf.Lerp(roll, rollTgt, 1f - Mathf.Exp(-TILT_LERP * dt));
        boardRoot.localRotation = Quaternion.Euler(pitch * Mathf.Rad2Deg, 0f, roll * Mathf.Rad2Deg);

        // gravity = world-down projected onto the board plane, expressed in board-local coords
        Vector3 n = boardRoot.up;
        Vector3 gWorld = Vector3.down * GACCEL;
        Vector3 gPlane = gWorld - Vector3.Dot(gWorld, n) * n;
        Vector3 gLocal = boardRoot.InverseTransformDirection(gPlane);

        vx += gLocal.x * dt;
        vz += gLocal.z * dt;
        // rolling resistance
        float damp = Mathf.Exp(-FRICTION * dt);
        vx *= damp; vz *= damp;
        // clamp speed
        float sp = Mathf.Sqrt(vx * vx + vz * vz);
        if (sp > VMAX) { vx *= VMAX / sp; vz *= VMAX / sp; }

        bx += vx * dt;
        bz += vz * dt;

        ResolveWalls();

        // hole / pip / goal checks (arithmetic)
        Vector2 pos = new Vector2(bx, bz);
        foreach (var h in holes)
        {
            float grab = h.goal ? h.r + MR * 0.2f : h.r + MR * 0.1f;
            if (Vector2.Distance(pos, new Vector2(h.x, h.z)) < grab - MR * 0.55f)
            {
                fallSpin = new Vector3(Random.Range(-1f, 1f), Random.Range(-1f, 1f), Random.Range(-1f, 1f)).normalized * 720f;
                FallInHole(h);
                return;
            }
        }
        for (int i = 0; i < pips.Count; i++)
        {
            var p = pips[i];
            if (p.taken) continue;
            if (Vector2.Distance(pos, new Vector2(p.x, p.z)) < PIP_R + MR)
            {
                p.taken = true; if (p.tr) p.tr.gameObject.SetActive(false);
                pipsGot++;
                comboC++; comboMax = Mathf.Max(comboMax, comboC);
                mult = Mathf.Clamp(1f + comboC * 0.25f, 1f, 8f);
                int gain = Mathf.RoundToInt(10 * mult) * (fever ? 2 : 1);
                score += gain;
                int step = Mathf.Clamp(comboC - 1, 0, PENTA.Length - 1);
                Juice.Blip(PENTA[step], 0.09f, 0.4f);
                Juice.Pop(p.tr != null ? p.tr.position : MarbleWorld(), new Color(1f, 0.85f, 0.3f), 8);
            }
        }
    }

    void EaseTilt(float dt, Vector2 tt)
    {
        pitch = Mathf.Lerp(pitch, 0f, 1f - Mathf.Exp(-TILT_LERP * dt));
        roll  = Mathf.Lerp(roll, 0f, 1f - Mathf.Exp(-TILT_LERP * dt));
        boardRoot.localRotation = Quaternion.Euler(pitch * Mathf.Rad2Deg, 0f, roll * Mathf.Rad2Deg);
    }

    // circle (marble) vs axis-aligned wall segments
    void ResolveWalls()
    {
        for (int it = 0; it < 2; it++)   // a couple of passes for corners
        {
            foreach (var w in walls)
            {
                // closest point on segment to (bx,bz)
                float cx, cz;
                if (Mathf.Abs(w.x2 - w.x1) >= Mathf.Abs(w.z2 - w.z1))
                {
                    // horizontal
                    cx = Mathf.Clamp(bx, Mathf.Min(w.x1, w.x2), Mathf.Max(w.x1, w.x2));
                    cz = w.z1;
                }
                else
                {
                    cx = w.x1;
                    cz = Mathf.Clamp(bz, Mathf.Min(w.z1, w.z2), Mathf.Max(w.z1, w.z2));
                }
                float dx = bx - cx, dz = bz - cz;
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                float minD = MR + WT;
                if (d < minD)
                {
                    float nx, nz;
                    if (d > 1e-4f) { nx = dx / d; nz = dz / d; }
                    else { nx = 0f; nz = 1f; }
                    float push = minD - d;
                    bx += nx * push; bz += nz * push;
                    float vn = vx * nx + vz * nz;
                    if (vn < 0f)
                    {
                        vx -= (1f + RESTITUTION) * vn * nx;
                        vz -= (1f + RESTITUTION) * vn * nz;
                    }
                }
            }
        }
        // hard clamp inside board just in case
        bx = Mathf.Clamp(bx, -HX + MR, HX - MR);
        bz = Mathf.Clamp(bz, -HZ + MR, HZ - MR);
    }

    // ===================================================================== visuals + hud
    void UpdateVisualsAndHud(float dt)
    {
        // marble position on the plane + rolling spin
        if (marblePos != null) marblePos.localPosition = new Vector3(bx, 0f, bz);
        if (state == State.Play && marbleMesh != null)
        {
            Vector3 mv = new Vector3(vx, 0f, vz);
            float sp = mv.magnitude;
            if (sp > 0.05f)
            {
                Vector3 axis = Vector3.Cross(Vector3.up, mv.normalized);
                marbleMesh.Rotate(axis, sp * dt / MR * Mathf.Rad2Deg, Space.World);
            }
        }

        // marble / goal glow pulse; fever gold
        float pulse = 0.6f + 0.4f * Mathf.Sin(Time.time * 4f);
        if (goalCoreMat != null)
        {
            var gc = new Color(0.55f, 1f, 0.7f, 0.5f + 0.4f * pulse);
            goalCoreMat.color = gc;
        }
        if (marbleMat != null)
        {
            Color baseC = fever ? new Color(1f, 0.82f, 0.35f) : new Color(0.85f, 0.90f, 1f);
            if (marbleMat.HasProperty("_EmissionColor"))
                marbleMat.SetColor("_EmissionColor", baseC * (fever ? 0.7f : 0.15f));
        }
        if (glowRingMat != null)
            glowRingMat.color = fever ? new Color(1f, 0.8f, 0.3f, 0.9f) : new Color(0.5f, 0.85f, 1f, 0.8f);

        feverFlash = Mathf.Lerp(feverFlash, fever ? 0.14f : 0f, dt * 4f);
        if (feverTintMat != null) feverTintMat.color = new Color(1f, 0.7f, 0.2f, feverFlash);

        // camera follows marble slightly + aspect-adaptive framing
        FrameCamera(dt);
        LayoutHud();
    }

    void FrameCamera(float dt)
    {
        float aspect = (Screen.height > 0) ? (float)Screen.width / Screen.height : 1.6f;

        // Fit the whole board: derive a slant distance R that keeps both the board WIDTH (binding on
        // portrait) and DEPTH (binding on landscape) inside the frustum, then place the camera up and
        // back along a fixed downward pitch. This makes the framing correct at any aspect.
        // boardHalf is padded beyond the true rim so a fully TILTED board (its corners swing up to a
        // few units vertically at max tilt) still stays inside the frame.
        const float boardHalf = 10.6f;                // half board span incl. rim + tilt-swing margin
        float vHalf = FOV * 0.5f * Mathf.Deg2Rad;
        float hHalf = Mathf.Atan(Mathf.Tan(vHalf) * Mathf.Max(0.2f, aspect));
        float Rwidth  = boardHalf / Mathf.Max(0.02f, Mathf.Tan(hHalf));
        float Rheight = boardHalf / Mathf.Max(0.02f, Mathf.Tan(vHalf)) * 0.92f;
        float R = Mathf.Max(Rwidth, Rheight) * 1.14f;

        const float pitchCam = 50f * Mathf.Deg2Rad;
        float height = R * Mathf.Sin(pitchCam);
        float back   = R * Mathf.Cos(pitchCam);

        Vector3 look = boardRoot.position + new Vector3(0f, 0f, 0.5f);
        Vector3 target = look + new Vector3(0f, height, -back);
        cam.position = Vector3.SmoothDamp(cam.position, target, ref camVel, 0.25f, 400f, dt);
        cam.LookAt(look);

        // fog scaled to the framing so both close (landscape) and far (portrait) keep atmosphere
        RenderSettings.fogStartDistance = R * 0.55f;
        RenderSettings.fogEndDistance   = R * 2.1f;

        // HUD half-extents at the HUD plane (independent of framing distance)
        float hz = 6.2f;
        halfH = Mathf.Tan(vHalf) * hz;
        halfW = halfH * aspect;
        hudScale = Mathf.Clamp(halfH / 5.4f, 0.9f, 1.25f);
    }

    void LayoutHud()
    {
        float pad = 0.5f * hudScale;
        Place(hudScore, new Vector3(-halfW + pad, halfH - pad, 6.2f), 34);
        Place(hudBest,  new Vector3(halfW - pad, halfH - pad, 6.2f), 26);
        Place(hudBoard, new Vector3(-halfW + pad, halfH - pad * 2.3f, 6.2f), 22);
        Place(comboText, new Vector3(0f, -halfH * 0.34f, 6.2f), 40);
        Place(banner, new Vector3(0f, halfH * 0.14f, 6.1f), 46);
        Place(hint, new Vector3(0f, -halfH + pad * 1.1f, 6.2f), 22);
        Place(dbg, new Vector3(-halfW + pad, halfH - pad * 3.6f, 6.0f), 16);

        bool portrait = halfW < halfH;

        hudScore.text = "SCORE " + score;
        hudBest.text = "BEST " + best;
        hudBoard.text = "BOARD " + board + (fever ? "   FEVER x2" : "");
        hudBoard.color = fever ? new Color(1f, 0.85f, 0.35f) : new Color(0.6f, 0.95f, 0.8f);

        // combo
        if (state == State.Play && comboC >= 2)
        {
            comboText.text = "CHAIN x" + comboC + "  (" + mult.ToString("0.0") + "x)";
            comboText.gameObject.SetActive(true);
        }
        else comboText.gameObject.SetActive(false);

        // banner
        if (bannerTimer > 0f) { bannerTimer -= Time.deltaTime; banner.gameObject.SetActive(true); }
        else if (state != State.Over) banner.gameObject.SetActive(false);

        if (state == State.Over)
        {
            banner.gameObject.SetActive(true);
            banner.text = portrait ? ("TIME UP\nSCORE " + score + "\nBEST " + best + "\nTAP / R")
                                   : ("TIME UP   SCORE " + score + "   BEST " + best + "   (TAP / R)");
            banner.fontSize = portrait ? 34 : 40;
            hint.gameObject.SetActive(false);
        }
        else
        {
            banner.fontSize = 46;
            hint.gameObject.SetActive(true);
            hint.text = attract ? "DEMO — press a key / tap to play"
                                : (portrait ? "TILT to roll to the GOAL" : "TILT the board (arrows / drag / WASD) — roll the marble to the green GOAL");
        }

        // TIME bar layout (top center, under score row)
        float barW = halfW * 1.3f;
        float barH = 0.28f * hudScale;
        float barY = halfH - pad * 3.0f;
        if (timeBarBG != null)
        {
            timeBarBG.localPosition = new Vector3(0f, barY, 6.15f);
            timeBarBG.localScale = new Vector3(barW + 0.14f, barH + 0.1f, 1f);
        }
        if (timeBarFill != null)
        {
            float f = Mathf.Clamp01(timeLeft / TIME_CAP);
            timeBarFill.localScale = new Vector3(Mathf.Max(0.001f, barW * f), barH, 1f);
            timeBarFill.localPosition = new Vector3(-barW * 0.5f + barW * f * 0.5f, barY, 6.14f);
            // color shifts to red when low
            Color low = new Color(1f, 0.3f, 0.25f), ok = new Color(0.3f, 0.95f, 1f);
            timeFillMat.color = Color.Lerp(low, ok, Mathf.Clamp01((timeLeft - 3f) / 6f));
        }

        if (showDbg)
        {
            dbg.text = string.Format(
                "fps {0:0}\nstate {1}  attract {2}\nboard {3} rows {4}\nbx {5:0.0} bz {6:0.0}\nvx {7:0.0} vz {8:0.0} sp {9:0.0}\npitch {10:0.0} roll {11:0.0}\ntilt {12:0.00},{13:0.00}\ntime {14:0.0}\ncombo {15} mult {16:0.0}\npips {17}/{18}  chain {19} fever {20}\nwalls {21} holes {22} wp {23}/{24}",
                fps, state, attract, board, rowsCur, bx, bz, vx, vz,
                Mathf.Sqrt(vx * vx + vz * vz), pitch * Mathf.Rad2Deg, roll * Mathf.Rad2Deg,
                tiltTarget.x, tiltTarget.y, timeLeft, comboC, mult, pipsGot, pipsOnBoard,
                cleanChain, fever, walls.Count, holes.Count, wpIdx, waypoints.Count);
        }
    }

    void Place(TextMesh t, Vector3 lp, int size)
    {
        t.transform.localPosition = lp;
        t.transform.localRotation = Quaternion.identity;
        t.fontSize = size;
        t.characterSize = 0.026f * hudScale;
    }
}
