using System;
using System.Collections.Generic;
using System.IO;
using ModTheDice.Logging;
using UnityEngine;

namespace ModTheDice.Registries
{
    public static class AssetLoader
    {
        private static readonly Dictionary<string, Sprite> SpriteCache = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);

        public static Sprite? LoadSpriteFromFile(string fullPath, float pixelsPerUnit = 100f)
        {
            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            {
                return null;
            }

            if (SpriteCache.TryGetValue(fullPath, out var cached) && cached != null)
            {
                return cached;
            }

            try
            {
                var bytes = File.ReadAllBytes(fullPath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false);
                tex.name = Path.GetFileNameWithoutExtension(fullPath);
                if (!ImageConversion.LoadImage(tex, bytes, markNonReadable: false))
                {
                    UnityEngine.Object.Destroy(tex);
                    ModLog.Warn($"ImageConversion.LoadImage failed for '{fullPath}'");
                    return null;
                }

                tex.filterMode = FilterMode.Bilinear;
                tex.wrapMode = TextureWrapMode.Clamp;

                var sprite = Sprite.Create(
                    tex,
                    new Rect(0f, 0f, tex.width, tex.height),
                    new Vector2(0.5f, 0.5f),
                    pixelsPerUnit);
                sprite.name = tex.name;
                UnityEngine.Object.DontDestroyOnLoad(tex);
                UnityEngine.Object.DontDestroyOnLoad(sprite);

                SpriteCache[fullPath] = sprite;
                return sprite;
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"Failed to load sprite from '{fullPath}'");
                return null;
            }
        }

        /// <summary>
        /// Creates a simple procedural colored placeholder sprite so cards/relics never crash with null art during prototyping.
        /// </summary>
        public static Sprite CreatePlaceholderSprite(string name, Color color, int width = 128, int height = 128)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false) { name = name };
            var pixels = new Color[width * height];
            var border = new Color(color.r * 0.5f, color.g * 0.5f, color.b * 0.5f, 1f);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    bool isBorder = x < 4 || y < 4 || x >= width - 4 || y >= height - 4;
                    pixels[y * width + x] = isBorder ? border : color;
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();

            var sprite = Sprite.Create(tex, new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f), 100f);
            sprite.name = name;
            UnityEngine.Object.DontDestroyOnLoad(tex);
            UnityEngine.Object.DontDestroyOnLoad(sprite);
            return sprite;
        }
    }
}
