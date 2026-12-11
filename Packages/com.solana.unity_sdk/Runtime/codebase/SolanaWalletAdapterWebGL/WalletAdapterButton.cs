using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
public class WalletAdapterButton: MonoBehaviour
    {
        [Serializable]
        public class WalletIconOverride
        {
            public string walletName;
            public Sprite icon;
        }

        public TextMeshProUGUI WalletNameLabel;
        public GameObject DetectedLabel;
        public GameObject Icon;
        public string Name { get; set; }

        public Action<string> OnSelectedAction;
        public void OnSelected()
        {
            OnSelectedAction?.Invoke(Name);
        }

        /// <summary>Per-wallet-name icon art (e.g. Phantom/Backpack/Solflare) used instead of the
        /// icon the browser reports for that wallet. Unmatched wallets fall back to wallet.icon.</summary>
        public List<WalletIconOverride> walletIconOverrides = new();

        private Sprite FindIconOverride(string walletName)
        {
            foreach (var entry in walletIconOverrides)
            {
                if (entry != null && string.Equals(entry.walletName, walletName, StringComparison.OrdinalIgnoreCase))
                    return entry.icon;
            }
            return null;
        }

        /// <summary>Fills every field of this button from one wallet entry. A matching entry in
        /// <see cref="walletIconOverrides"/> is drawn on <see cref="Icon"/> instead of decoding
        /// <paramref name="wallet"/>.icon.</summary>
        public void SetData(SolanaWalletAdapterWebGL.WalletSpecs wallet, Action<string> onSelectedAction)
        {
            Name = wallet.name;
            WalletNameLabel.text = wallet.name;
            DetectedLabel.GetComponent<TextMeshProUGUI>().enabled = wallet.installed;
            OnSelectedAction = onSelectedAction;

            var iconImage = Icon.GetComponent<Image>();
            var customIcon = FindIconOverride(wallet.name);
            if (customIcon != null)
            {
                iconImage.sprite = customIcon;
                return;
            }

            // Both steps below are failure-prone on data this code doesn't control — the browser
            // reports whatever string the wallet extension hands over. Convert.FromBase64String
            // throws on a malformed one, and LoadImage returns false (rather than throwing) for
            // bytes it can't decode, leaving tex as the 2x2 placeholder it was constructed as.
            // Left unchecked that placeholder gets recolored and stretched across the icon slot
            // as a solid white block, which reads as a deliberate icon rather than a failure.
            // Bail instead and leave whatever the prefab already has on Icon.
            var tex = new Texture2D(2, 2);
            try
            {
                if (!tex.LoadImage(Convert.FromBase64String(wallet.icon)))
                {
                    Debug.LogWarning($"[WalletAdapterButton] Could not decode the reported icon for '{wallet.name}', keeping the default.");
                    return;
                }
            }
            catch (FormatException e)
            {
                Debug.LogWarning($"[WalletAdapterButton] Reported icon for '{wallet.name}' isn't valid base64 ({e.Message}), keeping the default.");
                return;
            }

            // Browser-reported wallet icons come in whatever colors that wallet's extension
            // uses; recolor to white (keeping each pixel's alpha) so unmatched wallets render
            // as a white glyph on a transparent background, matching the custom icon art above.
            //
            // Only when the icon actually carries transparency, though: an icon drawn as a fully
            // opaque tile (logo on its own solid background, no alpha anywhere) has its entire
            // shape in the color channels, so whiting those out leaves nothing but a white
            // rectangle. For those the original colors are the lesser mismatch.
            var pixels = tex.GetPixels32();
            var hasTransparency = false;
            foreach (var pixel in pixels)
            {
                if (pixel.a == 255) continue;
                hasTransparency = true;
                break;
            }

            if (hasTransparency)
            {
                for (var i = 0; i < pixels.Length; i++)
                {
                    pixels[i].r = 255;
                    pixels[i].g = 255;
                    pixels[i].b = 255;
                }
                tex.SetPixels32(pixels);
                tex.Apply();
            }

            iconImage.sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), Vector2.zero);
        }
    }
}
