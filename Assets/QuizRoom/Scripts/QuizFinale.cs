using System;
using UnityEngine;

namespace CampusCommons.Quiz
{
    internal sealed class QuizFinale : IDisposable
    {
        internal const float Duration = 5f;
        readonly GameObject stage = new GameObject("Quiz result stage");
        readonly QuizFinaleActor[] actors = new QuizFinaleActor[2];
        float start;
        bool initialized;
        int winner;
        string headline, runnerUp;
        bool showing;
        GUIStyle title;
        Material ringMaterial;
        Transform stool;
        readonly Transform[] halos = new Transform[2];
        readonly Light[] lights = new Light[2];
        static readonly Color Gold = new Color(1, .77f, .27f);
        static readonly Color Ice = new Color(.53f, .84f, 1);
        static readonly Color Violet = new Color(.77f, .64f, 1);

        internal QuizFinale() { stage.SetActive(false); }
        internal bool HasActor(int slot) => actors[slot] != null;
        internal void Capture(int slot, Transform source, QuizDuelPlayer participant) =>
            actors[slot] = new QuizFinaleActor(source, stage.transform, participant);

        internal void CaptureEquipped(int slot, Transform baseBody, QuizDuelPlayer participant) =>
            actors[slot] = new QuizFinaleActor(baseBody, stage.transform, participant, true);

        internal static int Winner(QuizDuelResult a, QuizDuelResult b)
        {
            float Points(QuizDuelResult result) => result.max_points > 0 ? result.earned_points : result.score;
            int comparison = Points(a).CompareTo(Points(b));
            return comparison == 0 ? -1 : comparison > 0 ? a.slot : b.slot;
        }

        internal bool Present(QuizDuelState state, Vector3 board, Camera camera)
        {
            if (state.results?.Length != 2) return false;
            if (!initialized)
            {
                initialized = true;
                // Account for normal polling skew while keeping a presentation for a late viewer.
                start = Time.unscaledTime - Mathf.Clamp(state.results_elapsed_ms * .001f, 0, 1f);
                winner = Winner(state.results[0], state.results[1]);
                var winningResult = state.results[0].slot == winner ? state.results[0] : state.results[1];
                headline = winner < 0 ? "무승부" : winningResult.nickname + " 승리";
                var other = state.results[0].slot == winner ? state.results[1] : state.results[0];
                runnerUp = winner < 0 ? null : other.nickname + " 패배";
                var shader = Shader.Find("Sprites/Default");
                if (shader)
                {
                    ringMaterial = new Material(shader);
                    for (int i = 0; i < 2; i++) BuildSpot(i);
                }
            }
            if (!stool && winner >= 0)
            {
                stool = new GameObject("Loser seat").transform;
                stool.SetParent(stage.transform, false);
                AddSeatPart(new Vector3(0, -.035f, 0), new Vector3(.49f, .045f, .42f));
                for (int side = -1; side <= 1; side += 2)
                    for (int end = -1; end <= 1; end += 2)
                        AddSeatPart(new Vector3(side * .16f, -.29f, end * .14f), new Vector3(.04f, .27f, .04f));
            }
            float t = Time.unscaledTime - start;
            if (t >= Duration) return false;
            showing = true;
            var center = new Vector3(board.x, .04f, board.z - 1.4f);
            for (int slot = 0; slot < 2; slot++)
            {
                Vector3 mark = center + Vector3.right * (slot == 0 ? -1.06f : 1.06f);
                actors[slot]?.Pose(mark, winner < 0 ? 0 : winner == slot ? 1 : -1, t);
                if (stool && slot != winner && actors[slot] != null)
                    stool.position = actors[slot].SeatPoint;
                if (halos[slot])
                {
                    halos[slot].SetPositionAndRotation(mark + Vector3.up * .035f, Quaternion.Euler(0, 28 * t, 0));
                    lights[slot].transform.position = mark + new Vector3(0, 1.9f, -1.4f);
                }
            }
            stage.SetActive(true);
            float halfHeight = Mathf.Max(1.90f, 2.45f / Mathf.Max(.1f, camera.aspect));
            float distance = halfHeight / Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f);
            camera.transform.SetPositionAndRotation(center + new Vector3(0, 1.36f, -distance - .4f * Mathf.Exp(-t * 2)),
                Quaternion.Euler(3, 0, 0));
            return true;
        }

        void AddSeatPart(Vector3 offset, Vector3 size)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            part.transform.SetParent(stool, false);
            part.transform.localPosition = offset;
            part.transform.localScale = size;
            var collider = part.GetComponent<Collider>();
            collider.enabled = false;
            UnityEngine.Object.Destroy(collider);
            var tint = new MaterialPropertyBlock();
            tint.SetColor("_Color", new Color(.21f, .14f, .10f));
            part.GetComponent<Renderer>().SetPropertyBlock(tint);
        }

        void BuildSpot(int slot)
        {
            Color color = winner < 0 ? Violet : winner == slot ? Gold : Ice;
            var halo = new GameObject("Stage lights").transform;
            halo.SetParent(stage.transform, false);
            halos[slot] = halo;
            var lamp = new GameObject("Portrait light").AddComponent<Light>();
            lamp.transform.SetParent(stage.transform, false);
            lamp.color = Color.Lerp(color, Color.white, .65f);
            lamp.intensity = 1.5f;
            lamp.range = 3.6f;
            lights[slot] = lamp;
            for (int arc = 0; arc < 7; arc++)
            {
                var line = new GameObject("Light arc").AddComponent<LineRenderer>();
                line.transform.SetParent(halo, false);
                line.sharedMaterial = ringMaterial;
                line.useWorldSpace = false;
                line.widthMultiplier = arc == 0 ? .025f : .048f;
                line.startColor = line.endColor = color;
                line.positionCount = arc == 0 ? 65 : 12;
                float radius = arc == 0 ? .76f : .88f;
                for (int i = 0; i < line.positionCount; i++)
                {
                    float u = (float)i / (line.positionCount - 1);
                    float angle = (arc == 0 ? 360 * u : (arc - 1) * 60 + 38 * u) * Mathf.Deg2Rad;
                    line.SetPosition(i, new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius);
                }
            }
        }

        internal bool DrawNames(Camera camera, Action<Vector2, string, int> draw)
        {
            if (!showing || !camera) return false;
            foreach (var actor in actors)
            {
                if (actor == null) continue;
                var p = camera.WorldToScreenPoint(actor.NameAnchor);
                if (p.z > 0) draw(new Vector2(p.x, Screen.height - p.y), actor.Name, actor.Level);
            }
            return true;
        }

        static void RectFill(float x, float y, float w, float h, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
        }

        internal void DrawBanner()
        {
            if (!showing || Event.current.type != EventType.Repaint) return;
            float t = Time.unscaledTime - start;
            float w = Screen.width, h = Screen.height;
            var matrix = GUI.matrix;
            var tint = GUI.color;
            int depth = GUI.depth;
            GUI.depth = -9000;
            Color accent = winner < 0 ? Violet : Gold;
            float band = Mathf.Min(h * .205f, w * .19f);
            RectFill(0, 0, w, band, new Color(.025f, .034f, .085f, .94f));
            RectFill(0, band, w, 2, accent);
            RectFill(0, h * .968f, w, h * .032f, new Color(.025f, .034f, .085f, .95f));
            // Paired chevrons race towards the headline, and foil flecks fall along the wings.
            for (int i = 0; i < 64; i++)
            {
                float u = Mathf.Repeat(i * .618034f, 1);
                float y = Mathf.Repeat(i * .377f + t * (.14f + u * .12f), 1) * h;
                float x = (.014f + .23f * u + .016f * Mathf.Sin(t * 2 + i)) * w;
                if ((i & 1) == 0) x = w - x;
                GUIUtility.RotateAroundPivot(i * 47 + t * 88, new Vector2(x, y));
                RectFill(x, y, 2 + u * 4, 3 + u * 7, i % 3 == 0 ? Color.white : i % 3 == 1 ? accent : Violet);
                GUI.matrix = matrix;
            }
            for (int i = 0; i < 5; i++)
            {
                float x = w * (.06f + .043f * i + .012f * Mathf.Repeat(t, 1));
                for (int side = -1; side <= 1; side += 2)
                {
                    float px = side < 0 ? x : w - x;
                    GUIUtility.RotateAroundPivot(side * 30, new Vector2(px, band * .5f));
                    RectFill(px, band * .33f, w * .007f, band * .34f, accent);
                    GUI.matrix = matrix;
                }
            }
            if (title == null) title = new GUIStyle(GUI.skin.label) {
                font = Resources.Load<Font>("KIT/NotoSansKR"), fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter, padding = new RectOffset(), richText = false
            };
            GUI.color = Color.white;
            float topHeight = runnerUp == null ? band : band * .72f;
            DrawTitle(headline, new Rect(0, 0, w, topHeight), topHeight * (.65f + .09f * Mathf.Exp(-t * 5)), accent);
            if (runnerUp != null)
                DrawTitle(runnerUp, new Rect(0, topHeight, w, band - topHeight), band * .18f, Ice);
            GUI.matrix = matrix;
            GUI.color = tint;
            GUI.depth = depth;
        }

        void DrawTitle(string text, Rect rect, float size, Color color)
        {
            title.fontSize = Mathf.Max(1, Mathf.RoundToInt(size));
            float width = title.CalcSize(new GUIContent(text)).x;
            if (width > rect.width * .9f)
                title.fontSize = Mathf.Max(1, (int)(title.fontSize * rect.width * .9f / width));
            title.normal.textColor = color;
            GUI.Label(rect, text, title);
        }

        public void Dispose()
        {
            foreach (var actor in actors) actor?.Dispose();
            stage.SetActive(false);
            UnityEngine.Object.Destroy(stage);
            if (ringMaterial) UnityEngine.Object.Destroy(ringMaterial);
        }
    }
}
