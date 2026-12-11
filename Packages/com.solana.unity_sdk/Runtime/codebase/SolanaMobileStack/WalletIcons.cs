using System;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>LOCAL PATCH (PATCHES.md, "P14"). The wallet's REAL launcher icon as a Sprite:
    /// the sheet is a row of logos, and a row of text labels is a different screen. Never throws —
    /// a missing icon costs a placeholder, never a login.</summary>
    public static class WalletIcons
    {
        private const string HelperClass = "com.solana.unity.mwa.MwaChooserHelper";
        private const string UnityPlayerClass = "com.unity3d.player.UnityPlayer";

        // Cheapest way to tell a real icon from a truncated/garbage answer before LoadImage.
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        /// <summary>Upper bound on a decoded icon. The Java side clamps the raster to 192px, so
        /// anything past this is not an icon we asked for.</summary>
        public const int MaxIconBytes = 2 * 1024 * 1024;

        /// <summary>Base64 PNG of <paramref name="walletPackage"/>'s icon, or null on any failure
        /// and on every platform without a PackageManager.</summary>
        public static string QueryEncodedIcon(string walletPackage)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (string.IsNullOrEmpty(walletPackage))
                return null;

            try
            {
                using var unityPlayer = new AndroidJavaClass(UnityPlayerClass);
                using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                using var helper = new AndroidJavaClass(HelperClass);
                return helper.CallStatic<string>("queryWalletIcon", activity, walletPackage);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{WalletLog.Pick} icon read failed for {walletPackage}: " +
                                 $"{e.Message} — the sheet will draw a placeholder.");
                return null;
            }
#else
            return null;
#endif
        }

        /// <summary>Decodes what <see cref="QueryEncodedIcon"/> returned. Pure, so every guard is
        /// testable off device; anything but a plausible PNG decodes to null.</summary>
        public static byte[] DecodeIcon(string encoded)
        {
            if (string.IsNullOrWhiteSpace(encoded))
                return null;

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(encoded.Trim());
            }
            catch (FormatException)
            {
                return null;
            }

            if (bytes.Length < PngSignature.Length || bytes.Length > MaxIconBytes)
                return null;

            for (var i = 0; i < PngSignature.Length; i++)
            {
                if (bytes[i] != PngSignature[i])
                    return null;
            }

            return bytes;
        }

        /// <summary>A Sprite for decoded PNG bytes, corners rounded like the launcher's own icon
        /// shape, or null when the bytes are not a readable image.</summary>
        public static Sprite CreateSprite(byte[] png, float cornerRadiusFraction = 0.22f)
        {
            if (png == null || png.Length == 0)
                return null;

            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false)
            {
                name = "WalletIcon",
                wrapMode = TextureWrapMode.Clamp,
            };

            if (!texture.LoadImage(png) || texture.width <= 0 || texture.height <= 0)
            {
                Discard(texture);
                return null;
            }

            RoundCorners(texture, cornerRadiusFraction);
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f), 100f);
            sprite.name = "WalletIcon";
            return sprite;
        }

        /// <summary>The whole read, one call: JNI → bytes → Sprite. Null means "draw a
        /// placeholder", which is the only other option the sheet has.</summary>
        public static Sprite Load(string walletPackage)
            => CreateSprite(DecodeIcon(QueryEncodedIcon(walletPackage)));

        // Destroy() throws in the Editor outside play mode, which is where the guards are tested.
        private static void Discard(Texture2D texture)
        {
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(texture);
            else
                UnityEngine.Object.DestroyImmediate(texture);
        }

        // Alpha-only, so a legacy square icon reads as the same rounded tile as an adaptive one.
        private static void RoundCorners(Texture2D texture, float radiusFraction)
        {
            var radius = Mathf.Min(texture.width, texture.height) * Mathf.Clamp01(radiusFraction);
            if (radius < 1f)
                return;

            var pixels = texture.GetPixels32();
            var width = texture.width;
            var height = texture.height;

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var dx = Mathf.Max(radius - (x + 0.5f), (x + 0.5f) - (width - radius));
                    var dy = Mathf.Max(radius - (y + 0.5f), (y + 0.5f) - (height - radius));
                    if (dx <= 0f || dy <= 0f)
                        continue; // not in a corner box at all

                    var coverage = radius - Mathf.Sqrt(dx * dx + dy * dy);
                    if (coverage >= 0f)
                        continue;

                    var index = y * width + x;
                    var alpha = Mathf.Clamp01(1f + coverage) * pixels[index].a;
                    pixels[index].a = (byte)Mathf.RoundToInt(alpha);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: false);
        }
    }
}
