using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>Which corners a generated panel rounds.</summary>
    public enum RoundedCorners
    {
        /// <summary>All four — a pill, a handle, an icon tile.</summary>
        All,

        /// <summary>Top two only — a sheet whose bottom edge is the screen edge.</summary>
        TopOnly,
    }

    /// <summary>LOCAL PATCH (PATCHES.md, "P14"). Rounded-rect sprites generated at runtime, so the
    /// wallet sheet has a shape before an artist has drawn one. 9-sliced, so one small texture
    /// stretches to any panel size.</summary>
    public static class RoundedRectSprite
    {
        /// <summary>A sliced sprite whose corner radius is <paramref name="radius"/> pixels. Set
        /// the Image to <c>Image.Type.Sliced</c>, or the corners scale with the panel.</summary>
        public static Sprite Create(float radius, Color color, RoundedCorners corners = RoundedCorners.All)
        {
            var r = Mathf.Max(1f, radius);
            var side = Mathf.CeilToInt(r) * 2 + 2; // +2 so the slice centre is never empty
            var texture = new Texture2D(side, side, TextureFormat.RGBA32, mipChain: false)
            {
                name = "RoundedRect",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };

            var pixels = new Color32[side * side];
            var body = (Color32)color;

            for (var y = 0; y < side; y++)
            {
                for (var x = 0; x < side; x++)
                {
                    var alpha = CornerAlpha(x, y, side, r, corners);
                    var pixel = body;
                    pixel.a = (byte)Mathf.RoundToInt(body.a * alpha);
                    pixels[y * side + x] = pixel;
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: false);

            var border = new Vector4(r, r, r, r);
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, side, side),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            sprite.name = "RoundedRect";
            return sprite;
        }

        /// <summary>Coverage of one pixel, 0..1. Pure and public so the shape is testable without
        /// reading pixels back off a texture.</summary>
        public static float CornerAlpha(int x, int y, int side, float radius, RoundedCorners corners)
        {
            // Texture space is y-up, so "top" is the high-y edge — the same edge the sheet's
            // rounded corners are on once it is anchored to the bottom of the screen.
            var left = radius - (x + 0.5f);
            var right = (x + 0.5f) - (side - radius);
            var bottom = radius - (y + 0.5f);
            var top = (y + 0.5f) - (side - radius);

            var dx = Mathf.Max(left, right);
            var dy = corners == RoundedCorners.TopOnly ? top : Mathf.Max(bottom, top);
            if (dx <= 0f || dy <= 0f)
                return 1f;

            return Mathf.Clamp01(1f + (radius - Mathf.Sqrt(dx * dx + dy * dy)));
        }
    }
}
