// Part 4, phase A : captures éditeur pour le rapport (hiérarchies, inspecteurs, Animator, renderer, matériau).
// Éditeur FENÊTRÉ (sans -batchmode), pas de Play mode, aucune sauvegarde d'asset ni de scène.
// Chaque capture = une ou plusieurs prises ; une prise prépare la vue, attend, force le repeint des panneaux,
// capture la fenêtre principale par PrintWindow (PW_RENDERFULLCONTENT) DEUX fois (la 1re déclenche la
// présentation des surfaces des panneaux, seule la 2e est gardée), puis recadre sur les panneaux utiles.
// Les recadrages d'une même capture sont assemblés côte à côte ; le vide uniforme en bas est retiré.
// Lancement : Unity.exe -projectPath . -executeMethod FruitNinjaTools.Part4Captures.Run
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using BlendTree = UnityEditor.Animations.BlendTree;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace FruitNinjaTools
{
    public static class Part4Captures
    {
        const string ScenePath = "Assets/Scenes/FruitNinjaVR_Main.unity";
        const string OutDir = "Mesures/part34/captures";
        const string FullDir = "C:/Users/jungk/Documents/Fruit_Ninja/.aibox/scratch/hub-unity/p4cap";
        const string LogFile = "C:/Users/jungk/Documents/Fruit_Ninja/.aibox/scratch/hub-unity/p4cap/p4cap.txt";
        const string ControllerPath = "Assets/FruitNinja/Avatar/Animations/AC_PlayerAvatar.controller";
        const string RendererPath = "Assets/Settings/PC_Renderer.asset";
        const string GhostMatPath = "Assets/FruitNinja/Avatar/Shaders/M_Ghost.mat";
        const double Settle = 2.5, Second = 1.5;

        static readonly StringBuilder Log = new StringBuilder();
        static void L(string m) { Log.AppendLine(m); Debug.Log("[P4Cap] " + m); }

        class Shot { public Action setup; public Func<EditorWindow[]> panels; public Action after; }
        class Step { public string name; public List<Shot> shots; }
        static List<Step> steps;
        static int index, shotIndex, phase;   // phase 0 = préparer, 1 = 1re capture, 2 = 2e capture
        static double readyAt;
        static IntPtr hwnd;
        static readonly List<Texture2D> parts = new List<Texture2D>();

        public static void Run()
        {
            Directory.CreateDirectory(OutDir);
            Directory.CreateDirectory(FullDir);
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            BuildSteps();
            index = 0; shotIndex = 0; phase = 0;
            readyAt = EditorApplication.timeSinceStartup + 6.0;   // laisse l'éditeur finir de charger
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            L("demarrage : " + steps.Count + " captures");
        }

        static Shot S(Action setup, Func<EditorWindow[]> panels, Action after = null) => new Shot { setup = setup, panels = panels, after = after };

        // ------------------------------------------------------------------ captures
        static void BuildSteps()
        {
            var player = Root("PlayerAvatar");
            var ghostRig = Root("GhostRig");
            var ghostAvatar = Root("GhostAvatar");
            var tools = Root("GestureTools");
            var ikD = Deep(player.transform, "IK_BrasDroit");
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
            var renderer = AssetDatabase.LoadMainAssetAtPath(RendererPath);
            var ghostMat = AssetDatabase.LoadAssetAtPath<Material>(GhostMatPath);
            int layerD = Array.FindIndex(controller.layers, l => l.name == "Main droite");
            BlendTree tree = null;
            if (layerD >= 0)
                foreach (var s in controller.layers[layerD].stateMachine.states)
                    if (s.state.motion is BlendTree bt) { tree = bt; break; }
            L("reperes : player=" + (player != null) + " ghostRig=" + (ghostRig != null) + " ghostAvatar=" + (ghostAvatar != null) +
              " IK_BrasDroit=" + (ikD != null) + " layerMainDroite=" + layerD + " blendTree=" + (tree == null ? "NULL" : tree.name) +
              " renderer=" + (renderer != null) + " M_Ghost=" + (ghostMat != null));

            Action joueur = () =>
            {
                CollapseAll();
                Expand(player, false); Expand(Deep(player.transform, "Rig_Corps")?.gameObject, true);
                Expand(Deep(player.transform, "Skeleton")?.gameObject, false); Expand(Deep(player.transform, "Hips")?.gameObject, false);
                Select(player); FrameScene(player);
            };
            Action ghost = () =>
            {
                CollapseAll();
                Expand(ghostRig, true); Expand(ghostAvatar, false); Expand(Deep(ghostAvatar.transform, "Rig_Corps")?.gameObject, true);
                Expand(tools, false);
                Select(ghostRig); FrameScene(ghostAvatar);
            };
            Action maxHier = () => { var h = Hierarchy(); h.maximized = true; };
            Action unmaxHier = () => { var h = Hierarchy(); h.maximized = false; };

            steps = new List<Step>
            {
                new Step { name = "P4_hierarchie_joueur", shots = new List<Shot> {
                    S(joueur, () => new[] { SceneView.lastActiveSceneView as EditorWindow }),
                    S(maxHier, () => new[] { Hierarchy() }, unmaxHier) } },
                new Step { name = "P4_hierarchie_ghost", shots = new List<Shot> {
                    S(ghost, () => new[] { SceneView.lastActiveSceneView as EditorWindow }),
                    S(maxHier, () => new[] { Hierarchy() }, unmaxHier) } },
                new Step { name = "P4_ik_brasdroit", shots = new List<Shot> {
                    S(() => { OnlyExpanded(ikD.gameObject, null); Select(ikD.gameObject); }, () => new[] { Inspector() }) } },
                new Step { name = "P4_animator_layers", shots = new List<Shot> {
                    S(() => { Select(player); SetTool(AnimatorTool(), controller, 0, 0, null); }, () => new[] { AnimatorTool() }) } },
                new Step { name = "P4_blendtree_main", shots = new List<Shot> {
                    S(() => { Selection.activeObject = tree; SetTool(AnimatorTool(), controller, 0, layerD, tree); },
                      () => new[] { AnimatorTool(), Inspector() }) } },
                new Step { name = "P4_bodydriver", shots = new List<Shot> {
                    S(() => { Select(player); OnlyExpanded(player, typeof(AvatarBodyDriver)); }, () => new[] { Inspector() }) } },
                new Step { name = "P4_animatorparams", shots = new List<Shot> {
                    S(() => { Select(player); OnlyExpanded(player, typeof(AvatarAnimatorParameters)); }, () => new[] { Inspector() }) } },
                new Step { name = "P4_renderers_ghostprepass", shots = new List<Shot> {
                    S(() => { Selection.activeObject = renderer; Rebuild(); }, () => new[] { Inspector() }) } },
                new Step { name = "P4_m_ghost", shots = new List<Shot> {
                    S(() => { Selection.activeObject = ghostMat; Rebuild(); }, () => new[] { Inspector() }) } },
            };
        }

        // ------------------------------------------------------------------ boucle
        static void Tick()
        {
            if (EditorApplication.timeSinceStartup < readyAt) { ForcePaint(); return; }
            if (hwnd == IntPtr.Zero)
            {
                hwnd = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                if (hwnd == IntPtr.Zero) { readyAt = EditorApplication.timeSinceStartup + 1; return; }
                ShowWindow(hwnd, 3); SetForegroundWindow(hwnd);
                var hm = Hierarchy(); if (hm.maximized) hm.maximized = false;
                CloseFloatingInspectors();
                Hierarchy(); Inspector();
                readyAt = EditorApplication.timeSinceStartup + 2; return;
            }
            if (index >= steps.Count) { Finish(); return; }

            var step = steps[index];
            var shot = step.shots[shotIndex];
            try
            {
                if (phase == 0)
                {
                    SetForegroundWindow(hwnd);
                    shot.setup();
                    L(step.name + " prise " + (shotIndex + 1) + " : vue preparee");
                    phase = 1; readyAt = EditorApplication.timeSinceStartup + Settle; return;
                }
                if (phase == 1)
                {
                    // 1re capture jetée : elle force la présentation des surfaces des panneaux.
                    var t = Grab(out _, out _); UnityEngine.Object.DestroyImmediate(t);
                    phase = 2; readyAt = EditorApplication.timeSinceStartup + Second; return;
                }
                var full = Grab(out int w, out int h);
                File.WriteAllBytes(Path.Combine(FullDir, step.name + "_prise" + (shotIndex + 1) + "_full.png"), full.EncodeToPNG());
                foreach (var p in shot.panels().Where(p => p != null)) parts.Add(CropPanel(full, w, h, p, step.name));
                UnityEngine.Object.DestroyImmediate(full);
                shot.after?.Invoke();
            }
            catch (Exception e) { L(step.name + " : ERREUR " + e.Message); }

            phase = 0; shotIndex++;
            readyAt = EditorApplication.timeSinceStartup + 0.5;
            if (shotIndex >= step.shots.Count)
            {
                try { SaveComposite(step.name); } catch (Exception e) { L(step.name + " : ERREUR assemblage " + e.Message); }
                index++; shotIndex = 0;
            }
        }

        static void Finish()
        {
            EditorApplication.update -= Tick;
            var h = Hierarchy(); if (h.maximized) h.maximized = false;
            CloseFloatingInspectors();
            L("termine");
            File.WriteAllText(LogFile, Log.ToString());
            EditorApplication.Exit(0);
        }

        static void ForcePaint()
        {
            InternalEditorUtility.RepaintAllViews();
            var ri = typeof(EditorWindow).GetMethod("RepaintImmediately", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (ri == null) return;
            foreach (var w in new[] { Hierarchy(), Inspector(), SceneView.lastActiveSceneView as EditorWindow, AnimatorToolIfOpen() })
                if (w != null) { try { ri.Invoke(w, null); } catch { } }
        }

        // ------------------------------------------------------------------ capture et recadrage
        static Texture2D Grab(out int w, out int h)
        {
            ForcePaint();
            GetWindowRect(hwnd, out RECT r);
            winL = r.L; winT = r.T;
            w = r.R - r.L; h = r.B - r.T;
            return PrintWin(hwnd, w, h);
        }
        static int winL, winT;

        static Texture2D CropPanel(Texture2D full, int w, int h, EditorWindow p, string name)
        {
            float ppp = EditorGUIUtility.pixelsPerPoint;
            var pr = p.position;
            // marge haute : onglet de la zone d'ancrage
            int x = Mathf.Clamp(Mathf.RoundToInt(pr.x * ppp - winL) - 4, 0, w - 1);
            int y = Mathf.Clamp(Mathf.RoundToInt(pr.y * ppp - winT - 26 * ppp), 0, h - 1);
            int cw = Mathf.Min(Mathf.RoundToInt(pr.width * ppp) + 8, w - x);
            if (p.GetType().Name == "SceneHierarchyWindow") cw = Mathf.Min(cw, 1000);   // hiérarchie maximisée : la largeur utile suffit
            int ch = Mathf.Min(Mathf.RoundToInt(pr.height * ppp + 26 * ppp) + 4, h - y);
            var crop = new Texture2D(cw, ch, TextureFormat.RGBA32, false);
            crop.SetPixels(full.GetPixels(x, h - y - ch, cw, ch));
            crop.Apply();
            string tn = p.GetType().Name;
            if (tn == "InspectorWindow" || tn == "SceneHierarchyWindow") crop = TrimBottom(crop);   // pas la vue Scene (ciel uniforme)
            L(name + " : panneau " + p.GetType().Name + " (" + x + "," + y + " " + cw + "x" + ch + ") -> " + crop.width + "x" + crop.height);
            return crop;
        }

        // Retire la plus longue bande de lignes uniformes (fond vide du panneau), en gardant 24 px de chaque côté.
        static Texture2D TrimBottom(Texture2D t)
        {
            var px = t.GetPixels32();
            int w = t.width, h = t.height;
            int x0 = w / 20, x1 = w - w / 20;
            int bestStart = -1, bestLen = 0, runStart = -1;
            for (int y = 0; y <= h; y++)
            {
                bool uniform = false;
                if (y < h)
                {
                    uniform = true;
                    var bg = px[y * w + x0];
                    for (int x = x0; x < x1 && uniform; x += 2)
                    {
                        var c = px[y * w + x];
                        if (Mathf.Abs(c.r - bg.r) + Mathf.Abs(c.g - bg.g) + Mathf.Abs(c.b - bg.b) > 12) uniform = false;
                    }
                }
                if (uniform) { if (runStart < 0) runStart = y; }
                else if (runStart >= 0)
                {
                    if (y - runStart > bestLen) { bestLen = y - runStart; bestStart = runStart; }
                    runStart = -1;
                }
            }
            if (bestLen < 200) return t;
            int cutFrom = bestStart + 24, cutTo = bestStart + bestLen - 24;   // lignes [cutFrom, cutTo) retirées
            int nh = h - (cutTo - cutFrom);
            var r = new Texture2D(w, nh, TextureFormat.RGBA32, false);
            if (cutFrom > 0) r.SetPixels(0, 0, w, cutFrom, t.GetPixels(0, 0, w, cutFrom));
            if (h - cutTo > 0) r.SetPixels(0, cutFrom, w, h - cutTo, t.GetPixels(0, cutTo, w, h - cutTo));
            r.Apply();
            UnityEngine.Object.DestroyImmediate(t);
            return r;
        }

        static void SaveComposite(string name)
        {
            int gap = 12;
            int W = parts.Sum(p => p.width) + gap * (parts.Count - 1);
            int H = parts.Max(p => p.height);
            var outT = new Texture2D(W, H, TextureFormat.RGBA32, false);
            var fill = new Color32[W * H];
            for (int i = 0; i < fill.Length; i++) fill[i] = new Color32(25, 25, 25, 255);
            outT.SetPixels32(fill);
            int x = 0;
            foreach (var p in parts)
            {
                outT.SetPixels(x, H - p.height, p.width, p.height, p.GetPixels());   // alignées en haut
                x += p.width + gap;
                UnityEngine.Object.DestroyImmediate(p);
            }
            parts.Clear();
            outT.Apply();
            string file = Path.Combine(OutDir, name + ".png");
            File.WriteAllBytes(file, outT.EncodeToPNG());
            L(name + " : ecrit " + file + " " + W + "x" + H);
            UnityEngine.Object.DestroyImmediate(outT);
        }

        static Texture2D PrintWin(IntPtr h, int w, int ht)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            IntPtr bmp = CreateCompatibleBitmap(screen, w, ht);
            IntPtr old = SelectObject(mem, bmp);
            PrintWindow(h, mem, 2);
            SelectObject(mem, old);
            var bi = new BITMAPINFO();
            bi.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFO)) - 4;
            bi.biWidth = w; bi.biHeight = ht;   // positif : lignes de bas en haut, comme Texture2D
            bi.biPlanes = 1; bi.biBitCount = 32; bi.biCompression = 0;
            var buf = new byte[w * ht * 4];
            GetDIBits(mem, bmp, 0, (uint)ht, buf, ref bi, 0);
            DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
            for (int i = 0; i < buf.Length; i += 4) { byte b = buf[i]; buf[i] = buf[i + 2]; buf[i + 2] = b; buf[i + 3] = 255; }
            var tex = new Texture2D(w, ht, TextureFormat.RGBA32, false);
            tex.LoadRawTextureData(buf); tex.Apply();
            return tex;
        }

        // ------------------------------------------------------------------ fenêtres
        static readonly Assembly EditorAsm = typeof(EditorWindow).Assembly;
        // Fenêtres existantes d'abord (jamais de création pendant que la hiérarchie est maximisée).
        static EditorWindow Find(string type)
        {
            var t = EditorAsm.GetType(type);
            var all = Resources.FindObjectsOfTypeAll(t).Cast<EditorWindow>().ToArray();
            return all.FirstOrDefault(w => w.docked) ?? all.FirstOrDefault();
        }
        static bool AnyMaximized() => Resources.FindObjectsOfTypeAll<EditorWindow>().Any(w => w.maximized);
        static EditorWindow Hierarchy() => Find("UnityEditor.SceneHierarchyWindow") ??
            EditorWindow.GetWindow(EditorAsm.GetType("UnityEditor.SceneHierarchyWindow"), false, null, false);
        static EditorWindow Inspector() => Find("UnityEditor.InspectorWindow") ??
            (AnyMaximized() ? null : EditorWindow.GetWindow(EditorAsm.GetType("UnityEditor.InspectorWindow"), false, null, false));

        // Ferme les inspecteurs flottants (créés par erreur lors d'un run précédent) : la disposition reste celle de l'utilisateur.
        static void CloseFloatingInspectors()
        {
            var t = EditorAsm.GetType("UnityEditor.InspectorWindow");
            foreach (var w in Resources.FindObjectsOfTypeAll(t).Cast<EditorWindow>().ToArray())
                if (!w.docked) { L("inspecteur flottant ferme : " + w.position); w.Close(); }
        }

        static Type animatorToolType;
        static Type ToolType() => animatorToolType ??= AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("UnityEditor.Graphs.AnimatorControllerTool")).FirstOrDefault(t => t != null);
        static EditorWindow AnimatorToolIfOpen() => ToolType() == null ? null : Resources.FindObjectsOfTypeAll(ToolType()).FirstOrDefault() as EditorWindow;
        static EditorWindow AnimatorTool()
        {
            var existing = AnimatorToolIfOpen();
            if (existing != null) return existing;
            // ancré à côté de la vue Scene, dans la fenêtre principale
            var gm = typeof(EditorWindow).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.Name == "GetWindow" && m.IsGenericMethod && m.GetParameters().Length == 3 && m.GetParameters()[2].ParameterType == typeof(Type[]));
            var win = (EditorWindow)gm.MakeGenericMethod(ToolType()).Invoke(null, new object[] { "Animator", true, new[] { typeof(SceneView) } });
            L("fenetre Animator ouverte, ancree=" + win.docked);
            return win;
        }

        static void SetTool(EditorWindow tool, AnimatorController ctrl, int tab, int layer, BlendTree tree)
        {
            var t = tool.GetType();
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            t.GetProperty("animatorController", F)?.SetValue(tool, ctrl);
            var fe = t.GetField("m_CurrentEditor", F);
            if (fe != null) fe.SetValue(tool, tab); else L("m_CurrentEditor absent");
            var pl = t.GetProperty("selectedLayerIndex", F);
            if (pl != null) pl.SetValue(tool, layer); else L("selectedLayerIndex absent");
            if (tree != null)
            {
                foreach (var m in t.GetMethods(F).Where(m => m.Name.Contains("BreadCrumb")))
                    L("signature : " + m.Name + "(" + string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")");
                var ab = t.GetMethods(F).FirstOrDefault(m => m.Name == "AddBreadCrumb");
                if (ab != null)
                {
                    var ps = ab.GetParameters();
                    var args = new object[ps.Length];
                    for (int i = 0; i < ps.Length; i++)
                    {
                        if (i == 0) args[i] = tree;
                        else if (ps[i].ParameterType == typeof(bool)) args[i] = true;
                        else if (ps[i].HasDefaultValue) args[i] = ps[i].DefaultValue;
                        else args[i] = ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null;
                    }
                    ab.Invoke(tool, args);
                    L("AddBreadCrumb(" + tree.name + ", " + (ps.Length - 1) + " param. de plus) appele");
                }
                else L("AddBreadCrumb absent");
            }
            tool.Focus(); tool.Repaint();
            L("Animator : ctrl=" + ctrl.name + " onglet=" + tab + " calque=" + layer + " (" + ctrl.layers[Mathf.Max(0, layer)].name + ")");
        }

        // ------------------------------------------------------------------ hiérarchie et inspecteur
        static void CollapseAll()
        {
            foreach (var go in EditorSceneManager.GetActiveScene().GetRootGameObjects()) HierCall("SetExpandedRecursive", go.GetInstanceID(), false);
        }

        static void Expand(GameObject go, bool recursive)
        {
            if (go == null) return;
            for (var t = go.transform.parent; t != null; t = t.parent) HierCall("SetExpanded", t.gameObject.GetInstanceID(), true);
            HierCall(recursive ? "SetExpandedRecursive" : "SetExpanded", go.GetInstanceID(), true);
        }

        static readonly HashSet<string> warned = new HashSet<string>();
        static void HierCall(string method, int id, bool expand)
        {
            var win = Hierarchy();
            var m = win.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(x => x.Name == method && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType == typeof(int));
            if (m == null) { if (warned.Add(method)) L("hierarchie : methode " + method + " absente"); return; }
            m.Invoke(win, new object[] { id, expand });
        }

        static void OnlyExpanded(GameObject go, Type keep)
        {
            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue;
                InternalEditorUtility.SetIsInspectorExpanded(c, keep == null || keep.IsInstanceOfType(c));
            }
            Rebuild();
        }

        static void Rebuild() { ActiveEditorTracker.sharedTracker.ForceRebuild(); Inspector().Repaint(); }

        static void Select(GameObject go) { Selection.activeGameObject = go; Rebuild(); }

        static void FrameScene(GameObject go)
        {
            var sv = SceneView.lastActiveSceneView;
            if (sv == null) return;
            sv.Show(); sv.Focus();   // onglet Scene au premier plan (l'Animator partage la même zone)
            var rs = go.GetComponentsInChildren<Renderer>(true);
            if (rs.Length == 0) return;
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            sv.Frame(b, true);
            sv.Repaint();
        }

        static GameObject Root(string name) =>
            EditorSceneManager.GetActiveScene().GetRootGameObjects().FirstOrDefault(g => g.name == name);

        static Transform Deep(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++) { var hit = Deep(root.GetChild(i), name); if (hit != null) return hit; }
            return null;
        }

        // ------------------------------------------------------------------ Win32
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFO
        {
            public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant; public uint bmiColors;
        }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFO bi, uint usage);
    }
}
