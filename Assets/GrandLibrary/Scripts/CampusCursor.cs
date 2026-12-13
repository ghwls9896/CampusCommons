using UnityEngine;

namespace CampusCommons.GrandLibrary
{
    internal static class CampusCursor
    {
        static Texture2D pointer;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Install()
        {
            if (Application.isBatchMode || pointer) return;

            // Rows start at the tip. The dark border keeps the arrow legible on paper.
            string[] rows = {
                "##",
                "#W##",
                "#WWW#",
                "#WWWW##",
                "#WWWWWW#",
                "#WWWWWWW##",
                "#WWWWWWWWW#",
                "#WWWWWWWWWW##",
                "#WWWWWWWWWWWW#",
                "#WWWWWWWWWWWWW##",
                "#WWWWWWWWWWWWWWW#",
                "#WWWWWWWWWMMMMMMM#",
                "#WWWWWWWWM########",
                "#WWWWWWWWM#",
                "#WWWWM#WWWM#",
                "#WWWM##WWWM#",
                "#WWM#  #WWWM#",
                "#WM#   #WWWM#",
                "#M#     #WWWM#",
                "##      #WWWM#",
                "         #MM#",
                "          ##"
            };
            const int size = 32;
            var pixels = new Color32[size * size];
            var ink = new Color32(26, 40, 55, 255);
            var pearl = new Color32(255, 252, 235, 255);
            var mint = new Color32(65, 211, 180, 255);
            for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
            {
                char mark = rows[y][x];
                if (mark == ' ') continue;
                pixels[(size - 1 - y) * size + x] = mark == '#' ? ink : mark == 'M' ? mint : pearl;
            }
            pointer = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Campus pointer", filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave
            };
            pointer.SetPixels32(pixels);
            pointer.Apply(false);
            Cursor.SetCursor(pointer, Vector2.zero, CursorMode.Auto);
            Application.quitting += Reset;
        }

        static void Reset()
        {
            Application.quitting -= Reset;
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
            Object.Destroy(pointer);
            pointer = null;
        }
    }
}
