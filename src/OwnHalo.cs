using UnityEngine;
using UnityEngine.Rendering;

namespace KorridorCoop
{
    /// <summary>
    /// Your own character only: a colored ring on the floor around you and a soft light of your color above you,
    /// so you can always spot yourself. Hidden while you're down. Toggle: config Visual/OwnHighlight or the co-op menu.
    /// </summary>
    internal static class OwnHalo
    {
        private static GameObject _go;
        private static LineRenderer _ring;
        private static Light _light;
        private static Material _mat;
        private const int Points = 48;
        private static readonly Vector3[] _pts = new Vector3[Points];

        public static void LateUpdate()
        {
            bool want = Net.Active && Coop.InRun && !Coop.Downed && Plugin.OwnHighlight.Value;
            Transform root = want ? Visuals.RigRoot() : null;
            if (root == null) { if (_go != null) _go.SetActive(false); return; }
            if (_go == null && !Create()) return;
            if (!_go.activeSelf) _go.SetActive(true);

            var col = Ui.ColorOf(Plugin.PlayerColor.Value);
            var c = new Color(col.r, col.g, col.b, 0.9f);
            _ring.startColor = c; _ring.endColor = c;
            try { _mat.SetColor("_BaseColor", c); _mat.SetColor("_Color", c); } catch { }
            _light.color = col;

            // ring on the floor, gently pulsing
            Vector3 p = root.position;
            float r = 0.62f + Mathf.Sin(Time.unscaledTime * 3f) * 0.04f;
            for (int i = 0; i < Points; i++)
            {
                float a = i * Mathf.PI * 2f / Points;
                _pts[i] = new Vector3(p.x + Mathf.Cos(a) * r, p.y + 0.04f, p.z + Mathf.Sin(a) * r);
            }
            _ring.SetPositions(_pts);
            _light.transform.position = p + Vector3.up * 1.6f;
        }

        private static bool Create()
        {
            try
            {
                _go = new GameObject("KorridorCoop_OwnHalo");
                Object.DontDestroyOnLoad(_go);

                var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Universal Render Pipeline/Unlit")
                         ?? Shader.Find("Sprites/Default");
                _mat = new Material(sh);
                _mat.renderQueue = 3100;

                var ringGo = new GameObject("Ring");
                ringGo.transform.SetParent(_go.transform, false);
                _ring = ringGo.AddComponent<LineRenderer>();
                _ring.useWorldSpace = true;
                _ring.loop = true;
                _ring.positionCount = Points;
                _ring.widthMultiplier = 0.07f;
                _ring.numCornerVertices = 2;
                _ring.sharedMaterial = _mat;
                _ring.shadowCastingMode = ShadowCastingMode.Off;
                _ring.receiveShadows = false;

                var lightGo = new GameObject("Glow");
                lightGo.transform.SetParent(_go.transform, false);
                _light = lightGo.AddComponent<Light>();
                _light.type = LightType.Point;
                _light.range = 3.2f;
                _light.intensity = 2.2f;
                _light.shadows = LightShadows.None;

                Plugin.Log.LogInfo($"[Visuals] own highlight created (shader '{(sh != null ? sh.name : "none")}')");
                return true;
            }
            catch (System.Exception e)
            {
                Plugin.LogOnce("halofail", "[Visuals] own highlight failed: " + e.Message);
                if (_go != null) Object.Destroy(_go);
                _go = null;
                return false;
            }
        }
    }
}
