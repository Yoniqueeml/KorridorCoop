using System.Collections.Generic;
using UnityEngine;

namespace KorridorCoop
{
    /// <summary>Hides a model completely while its player is downed.</summary>
    internal static class Blink
    {
        private sealed class Entry { public GameObject Root; public List<Renderer> Renderers = new(); }
        private static readonly Dictionary<System.IntPtr, Entry> _on = new();

        public static void Set(GameObject root, bool on, bool everything = false)
        {
            if (root == null) return;
            var key = root.Pointer;
            if (on == _on.ContainsKey(key)) return;
            if (on)
            {
                var e = new Entry { Root = root };
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                    if (r != null && r.enabled && (everything ? !IsText(r) : IsModelPart(r))) e.Renderers.Add(r);
                _on[key] = e;
            }
            else
            {
                foreach (var r in _on[key].Renderers) if (r != null) r.enabled = true;
                _on.Remove(key);
            }
        }

        /// <summary>Character meshes only: no texts (enemy HP, damage numbers), HUD, or anything under a camera.</summary>
        private static bool IsText(Renderer r)
        {
            try
            {
                var m = r.sharedMaterial;
                var sh = m != null && m.shader != null ? m.shader.name : "";
                return sh.Contains("TextMeshPro") || sh.Contains("TMP") || sh.Contains("Text") || sh.Contains("UI/");
            }
            catch { return true; }
        }

        private static bool IsModelPart(Renderer r)
        {
            try
            {
                if (r.GetComponentInParent<Camera>() != null || IsText(r)) return false;
                if (r.TryCast<SkinnedMeshRenderer>() != null) return true;
                if (r.TryCast<MeshRenderer>() != null)
                    return r.GetComponentInParent<Animator>() != null || r.GetComponentInParent<PlayerCannon>() != null
                           || r.GetComponentInParent<PlayerWeapon>() != null || Visuals.IsGunRenderer(r);
                return false;
            }
            catch { return false; }
        }

        public static void Forget(GameObject root)
        {
            if (root != null && _on.TryGetValue(root.Pointer, out var e))
            {
                foreach (var r in e.Renderers) if (r != null) r.enabled = true;
                _on.Remove(root.Pointer);
            }
        }

        /// <summary>Call every frame.</summary>
        public static void Update()
        {
            if (_on.Count == 0) return;
            const bool visible = false;   // downed players are fully invisible
            List<System.IntPtr> dead = null;
            foreach (var kv in _on)
            {
                if (kv.Value.Root == null) { (dead ??= new List<System.IntPtr>()).Add(kv.Key); continue; }
                foreach (var r in kv.Value.Renderers) if (r != null && r.enabled != visible) r.enabled = visible;
            }
            if (dead != null) foreach (var k in dead) _on.Remove(k);
        }
    }
}
