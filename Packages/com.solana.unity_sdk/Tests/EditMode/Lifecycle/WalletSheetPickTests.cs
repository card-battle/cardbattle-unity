using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>P14: the wallet question is answered by OUR bottom sheet — a row of real launcher
    /// icons — with P13's picker as the back road. Pure halves here; source guards for the rest.</summary>
    [Category("Lifecycle")]
    public class WalletSheetPickTests
    {
        private static string SdkRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..",
            "Packages", "com.solana.unity_sdk"));

        private static string ScriptsRoot => Path.Combine(Application.dataPath, "Scripts");

        private static byte[] SamplePng(int size = 8)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false);
            var pixels = new Color32[size * size];
            for (var i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(200, 40, 90, 255);
            texture.SetPixels32(pixels);
            texture.Apply();

            var png = texture.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(texture);
            return png;
        }

        // ---------------- B1: the icon, decoded ----------------

        [Test]
        public void DecodeIcon_ReadsARealIcon()
        {
            var encoded = Convert.ToBase64String(SamplePng());
            var decoded = WalletIcons.DecodeIcon(encoded);

            Assert.IsNotNull(decoded, "A PackageManager icon must survive the Base64 hop.");
            Assert.AreEqual(0x89, decoded[0], "The bytes must still be the PNG we encoded.");
        }

        [Test]
        public void DecodeIcon_TreatsAnEmptyAnswerAsNoIcon()
        {
            // "" is exactly what the Java side returns for a package with no drawable icon.
            foreach (var raw in new[] { null, "", "   ", "\n" })
            {
                Assert.IsNull(WalletIcons.DecodeIcon(raw),
                    $"'{raw ?? "<null>"}' must read as no icon, not as an error.");
            }
        }

        [Test]
        public void DecodeIcon_RejectsAnythingThatIsNotAPng()
        {
            Assert.IsNull(WalletIcons.DecodeIcon("not base64 at all !!"),
                "A malformed answer must not throw out of a login flow.");
            Assert.IsNull(WalletIcons.DecodeIcon(Convert.ToBase64String(new byte[] { 1, 2, 3 })),
                "Three bytes cannot be an icon.");
            Assert.IsNull(WalletIcons.DecodeIcon(Convert.ToBase64String(
                    new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x02, 0x03 })),
                "A GIF header is not the PNG the Java side promises to send.");
        }

        [Test]
        public void DecodeIcon_RejectsAnAbsurdlyLargeAnswer()
        {
            var tooBig = new byte[WalletIcons.MaxIconBytes + 1];
            tooBig[0] = 0x89; tooBig[1] = 0x50; tooBig[2] = 0x4E; tooBig[3] = 0x47;
            tooBig[4] = 0x0D; tooBig[5] = 0x0A; tooBig[6] = 0x1A; tooBig[7] = 0x0A;

            Assert.IsNull(WalletIcons.DecodeIcon(Convert.ToBase64String(tooBig)),
                "The raster is clamped to 192px, so anything this size is not our icon.");
        }

        [Test]
        public void CreateSprite_RoundsTheCornersAndKeepsTheMiddle()
        {
            var sprite = WalletIcons.CreateSprite(SamplePng(32));
            Assert.IsNotNull(sprite, "A readable PNG must produce a sprite.");

            var texture = sprite.texture;
            Assert.AreEqual(32, texture.width);
            Assert.AreEqual(255, texture.GetPixel(16, 16).a * 255f, 1f,
                "The middle of an icon must stay opaque.");
            Assert.AreEqual(0f, texture.GetPixel(0, 0).a, 0.02f,
                "The corner must be rounded off, or the row reads as squares.");

            UnityEngine.Object.DestroyImmediate(texture);
        }

        [Test]
        public void CreateSprite_HasNoIconRatherThanThrowing()
        {
            Assert.IsNull(WalletIcons.CreateSprite(null));
            Assert.IsNull(WalletIcons.CreateSprite(Array.Empty<byte>()));

            // A PNG header with nothing behind it: LoadImage refuses it, and the sheet must draw a
            // placeholder rather than lose the login.
            LogAssert.ignoreFailingMessages = true;
            Assert.IsNull(WalletIcons.CreateSprite(new byte[]
                { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 }));
            LogAssert.ignoreFailingMessages = false;
        }

        // ---------------- B2: the shape, generated ----------------

        [Test]
        public void CornerAlpha_RoundsTheCornersItIsAskedFor()
        {
            const int side = 42;
            const float radius = 20f;

            Assert.AreEqual(1f, RoundedRectSprite.CornerAlpha(side / 2, side / 2, side, radius,
                RoundedCorners.All), 0.001f, "The middle is never cut away.");
            Assert.AreEqual(0f, RoundedRectSprite.CornerAlpha(0, side - 1, side, radius,
                RoundedCorners.All), 0.02f, "The top corner must be rounded.");
            Assert.AreEqual(0f, RoundedRectSprite.CornerAlpha(0, 0, side, radius,
                RoundedCorners.All), 0.02f, "All means all four.");
        }

        [Test]
        public void CornerAlpha_LeavesTheBottomSquareForASheet()
        {
            const int side = 42;
            const float radius = 20f;

            Assert.AreEqual(1f, RoundedRectSprite.CornerAlpha(0, 0, side, radius,
                RoundedCorners.TopOnly), 0.001f,
                "A bottom sheet's bottom edge IS the screen edge; rounding it shows a notch of " +
                "the game through the panel.");
            Assert.AreEqual(0f, RoundedRectSprite.CornerAlpha(0, side - 1, side, radius,
                RoundedCorners.TopOnly), 0.02f, "The top corners are still rounded.");
        }

        [Test]
        public void Create_MakesASliceableSprite()
        {
            var sprite = RoundedRectSprite.Create(16f, new Color(0.1f, 0.2f, 0.3f, 1f),
                RoundedCorners.TopOnly);

            Assert.IsNotNull(sprite);
            Assert.AreEqual(new Vector4(16f, 16f, 16f, 16f), sprite.border,
                "Without a border the sprite cannot be sliced, and the corners stretch with the " +
                "panel instead of keeping their radius.");
            Assert.Greater(sprite.texture.width, 32,
                "The slice centre needs at least a pixel between the two corner borders.");

            var texture = sprite.texture;
            Assert.AreEqual(1f, texture.GetPixel(texture.width / 2, texture.height / 2).a, 0.01f);
            Assert.AreEqual(0f, texture.GetPixel(0, texture.height - 1).a, 0.05f);
            UnityEngine.Object.DestroyImmediate(texture);
        }

        // ---------------- B4: which UI asks, and the back road ----------------

        [Test]
        public void Decide_UsesTheSheetOnlyWhenItIsActuallyUp()
        {
            Assert.AreEqual(WalletPickSource.InAppSheet,
                WalletPickSourceChoice.Decide(sheetRegistered: true, sheetShown: true));
            Assert.AreEqual(WalletPickSource.SystemPicker,
                WalletPickSourceChoice.Decide(sheetRegistered: true, sheetShown: false),
                "A sheet that failed to build must not be waited on.");
            Assert.AreEqual(WalletPickSource.SystemPicker,
                WalletPickSourceChoice.Decide(sheetRegistered: false, sheetShown: false));
            Assert.AreEqual(WalletPickSource.SystemPicker,
                WalletPickSourceChoice.Decide(sheetRegistered: false, sheetShown: true),
                "Nothing can be shown by a sheet that was never registered.");
        }

        [Test]
        public void Explain_SaysOutLoudWhenItIsOnTheBackRoad()
        {
            StringAssert.Contains("FALLBACK", WalletPickSourceChoice.Explain(true, false),
                "A silent fallback is how P13's dialog would come back unnoticed.");
            StringAssert.DoesNotContain("FALLBACK", WalletPickSourceChoice.Explain(true, true));
            StringAssert.Contains("no in-app sheet", WalletPickSourceChoice.Explain(false, false));
        }

        [Test]
        public void TheSystemPickerIsStillThere_AsTheBackRoad()
        {
            // P14 changes WHO asks, not what happens afterwards. Deleting the system picker would
            // leave a phone whose Canvas is missing with no way to answer at all.
            Assert.AreEqual(1, Directory.GetFiles(SdkRoot, "SystemWalletPicker.cs",
                SearchOption.AllDirectories).Length);

            var loginScene = File.ReadAllText(Path.Combine(ScriptsRoot, "Scenes", "LoginScene.cs"));
            StringAssert.Contains("AskWhichWalletAsync", loginScene,
                "One entry point decides which UI asks.");
            StringAssert.Contains("AskSystemPickerAsync", loginScene,
                "And the system picker must still be reachable from it.");
        }

        [Test]
        public void OneAnswerVocabulary_ForBothWaysOfAsking()
        {
            // The sheet's answer goes through ParseResult/OutcomeFor, exactly like the system
            // picker's — a second parser would be a second way to get "which wallet" wrong.
            var pick = SystemWalletPicker.ParseResult(
                SystemWalletPicker.PickedAnswer("app.backpack.mobile.standalone"));
            Assert.AreEqual(SystemWalletPickStatus.Picked, pick.Status);
            Assert.AreEqual("app.backpack.mobile.standalone", pick.Package);
            Assert.AreEqual(SystemWalletPickOutcome.OpenChosen,
                SystemWalletPicker.OutcomeFor(pick.Status));

            Assert.AreEqual(SystemWalletPickStatus.Cancelled,
                SystemWalletPicker.ParseResult(SystemWalletPicker.CancelledAnswer).Status);
            foreach (var empty in new[] { null, "", "  " })
            {
                Assert.AreEqual(SystemWalletPickStatus.Cancelled,
                    SystemWalletPicker.ParseResult(SystemWalletPicker.PickedAnswer(empty)).Status,
                    "A tap that carries no package may not open anything.");
            }
        }

        // ---------------- the sheet itself, at source level ----------------

        [Test]
        public void TheJavaSideReadsTheRealLauncherIcon()
        {
            var java = File.ReadAllText(Path.Combine(SdkRoot, "Runtime", "Plugins",
                "SolanaMobileStack", "Android", "MwaChooserHelper.java"));

            StringAssert.Contains("queryWalletIcon", java);
            StringAssert.Contains("getApplicationIcon", java,
                "Only PackageManager knows what a wallet's logo is.");
            StringAssert.Contains("Base64.encodeToString", java,
                "One JNI string return has no array-marshalling surprises.");
            StringAssert.Contains("Bitmap.CompressFormat.PNG", java);
            StringAssert.Contains("icon.draw(new Canvas(bitmap))", java,
                "An adaptive icon has no bitmap of its own; casting to BitmapDrawable would drop " +
                "every modern wallet to a placeholder.");
        }

        [Test]
        public void TheSheetIsBuiltInCode_FromTheScannedList()
        {
            var view = File.ReadAllText(Path.Combine(ScriptsRoot, "UI", "Scene", "LoginScene",
                "LoginWalletSheetView.cs"));

            foreach (var required in new[]
                     {
                         "ScrollRect", "HorizontalLayoutGroup", "WalletIcons.Load",
                         "RoundedRectSprite", "IReadOnlyList<InstalledWallet>",
                     })
            {
                StringAssert.Contains(required, view, $"The sheet needs {required}.");
            }

            // The list is whatever this phone has installed. A package name in here would be a
            // wallet the sheet shows on a phone that does not have it.
            foreach (var hardcoded in new[]
                     { "app.phantom", "app.backpack", "com.solflare", "com.solanamobile" })
            {
                StringAssert.DoesNotContain(hardcoded, view,
                    $"{hardcoded} is hardcoded — the sheet must draw the scan's answer.");
            }

            StringAssert.DoesNotContain("AddComponent<RectMask2D>", view,
                "RectMask2D sets a clip keyword on the shared UI material and makes text " +
                "elsewhere flicker on Vulkan; the scroll viewport uses Mask.");
        }

        [Test]
        public void TheSheetAnswersByCallback_NotByWaiting()
        {
            var view = File.ReadAllText(Path.Combine(ScriptsRoot, "UI", "Scene", "LoginScene",
                "LoginWalletSheetView.cs"));

            foreach (var banned in new[]
                     { "Delay", "WaitForSeconds", "WaitUntil", "Sleep", "Time.time", "Stopwatch",
                         "Coroutine" })
            {
                StringAssert.DoesNotContain(banned, view,
                    $"The sheet must not wait on {banned}: the answer is a button press, and " +
                    "four earlier rounds died on timing.");
            }

            StringAssert.Contains("ChooseWallet", view, "One way in.");
            StringAssert.Contains("CancelWalletPick", view, "One way out.");
        }

        // ---------------- the sheet itself, BUILT and MEASURED ----------------

        // Assembly-CSharp cannot be referenced from an asmdef, so the real view is reached by
        // name. Reflection over a copy of the sheet would test the copy, not the sheet.
        private static Type SheetType => AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => { try { return a.GetType("LoginWalletSheetView"); } catch { return null; } })
            .FirstOrDefault(t => t != null);

        private static GameObject BuildTheSheet(params string[] names)
        {
            var type = SheetType;
            Assert.IsNotNull(type, "LoginWalletSheetView must be reachable from the editor domain.");

            var canvasGo = new GameObject("SheetTestCanvas", typeof(RectTransform), typeof(Canvas));
            canvasGo.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var canvasRect = (RectTransform)canvasGo.transform;
            canvasRect.sizeDelta = new Vector2(1200f, 2670f); // the project's reference resolution

            var uiGo = new GameObject("SheetTestUI", typeof(RectTransform));
            var uiRect = (RectTransform)uiGo.transform;
            uiRect.SetParent(canvasRect, worldPositionStays: false);
            uiRect.anchorMin = Vector2.zero;
            uiRect.anchorMax = Vector2.one;
            uiRect.offsetMin = Vector2.zero;
            uiRect.offsetMax = Vector2.zero;

            var wallets = names.Select(n => new InstalledWallet($"test.{n.ToLowerInvariant()}", n))
                .ToList();
            var build = type.GetMethod("BuildSheet", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(build, "BuildSheet(IReadOnlyList<InstalledWallet>) must exist.");
            build.Invoke(uiGo.AddComponent(type), new object[] { wallets });

            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(canvasRect);
            Canvas.ForceUpdateCanvases();
            return canvasGo;
        }

        private static IEnumerable<TextMeshProUGUI> LabelsOf(GameObject canvas) =>
            canvas.GetComponentsInChildren<TextMeshProUGUI>(includeInactive: true)
                .Where(t => t.gameObject.name == "Label");

        [Test]
        public void TheWalletNameIsActuallyDrawn_NotJustAssigned()
        {
            // P15: the label read `Phantom` and drew NOTHING. A LayoutElement pinned its box to 46
            // units; the font needs 46.4, and Ellipsis answers a line that does not fit by culling
            // it whole. text != rendered, so this measures the mesh, not the property.
            var canvas = BuildTheSheet("Phantom", "Backpack", "Solflare");
            try
            {
                var labels = LabelsOf(canvas).ToList();
                Assert.AreEqual(3, labels.Count, "One name under each icon.");

                foreach (var label in labels)
                {
                    label.ForceMeshUpdate(ignoreActiveState: true, forceTextReparsing: true);
                    var box = label.rectTransform.rect;

                    Assert.IsNotEmpty(label.text, "The name must be assigned at all.");
                    Assert.AreEqual(label.text.Length, label.textInfo.characterCount,
                        $"'{label.text}' was culled: {label.textInfo.characterCount} of " +
                        $"{label.text.Length} characters survived in a {box.width}x{box.height} box " +
                        $"needing {label.preferredWidth}x{label.preferredHeight}.");
                    Assert.Greater(label.textInfo.meshInfo[0].vertexCount, 0,
                        $"'{label.text}' produced no geometry — nothing reaches the screen.");
                    Assert.IsFalse(label.isTextTruncated,
                        $"'{label.text}' is truncated at character " +
                        $"{label.firstOverflowCharacterIndex} in a box {box.height} tall.");
                    Assert.GreaterOrEqual(box.height, label.preferredHeight,
                        $"The box for '{label.text}' is shorter than one line of its font — that " +
                        "is exactly what made P15 draw an empty label.");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvas);
            }
        }

        [Test]
        public void TheWalletNameSurvivesTheScrollMask()
        {
            // The row clips with Mask (stencil), NOT RectMask2D — see the view. Text under a
            // stencil needs its own masked material; without one the name silently vanishes.
            var canvas = BuildTheSheet("Phantom");
            try
            {
                Assert.IsNotNull(canvas.GetComponentInChildren<Mask>(),
                    "The scroll viewport must still clip with Mask.");

                var label = LabelsOf(canvas).Single();
                Assert.IsTrue(label.maskable, "A label outside the mask would spill past the row.");
                Assert.Greater(label.canvasRenderer.materialCount, 0);

                var material = label.canvasRenderer.GetMaterial(0);
                Assert.IsNotNull(material, "No material means no draw call.");
                Assert.AreEqual(1f, material.GetFloat("_Stencil"), 0.001f,
                    "Inside a Mask the text must render through the stencil the Mask wrote.");
                Assert.IsFalse(label.canvasRenderer.cull, "A culled renderer draws nothing.");
                Assert.AreEqual(1f, label.canvasRenderer.GetAlpha(), 0.001f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvas);
            }
        }

        [Test]
        public void ALongWalletNameIsTrimmed_NotDroppedAndNotSpilled()
        {
            // Ellipsis is still wanted — sideways. This is the half of P15's setting that was
            // right, and the reason the fix removed the fixed HEIGHT rather than the overflow mode.
            var canvas = BuildTheSheet("A Wallet With An Absurdly Long Name");
            try
            {
                var label = LabelsOf(canvas).Single();
                label.ForceMeshUpdate(ignoreActiveState: true, forceTextReparsing: true);

                Assert.Greater(label.textInfo.characterCount, 0,
                    "A name too wide to fit must still show its first characters.");
                Assert.Greater(label.textInfo.meshInfo[0].vertexCount, 0);
                Assert.Less(label.textInfo.characterCount, label.text.Length,
                    "…and the rest must be trimmed rather than drawn over the next wallet.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvas);
            }
        }

        [Test]
        public void NoSceneOrPrefabDependsOnTheSheet()
        {
            // The sheet is temporary scaffolding ahead of the Figma design, so it is added by
            // code. A serialized reference would have to be undone by the design pass.
            var scene = Path.Combine(Application.dataPath, "Scenes", "LoginScene.unity");
            Assert.IsTrue(File.Exists(scene), $"Expected the login scene at {scene}.");
            StringAssert.DoesNotContain("LoginWalletSheetView", File.ReadAllText(scene),
                "LoginSceneUI adds the sheet at runtime; the scene must not know about it.");

            StringAssert.Contains("AddComponent<LoginWalletSheetView>()",
                File.ReadAllText(Path.Combine(ScriptsRoot, "UI", "Scene", "LoginScene",
                    "LoginSceneUI.cs")),
                "…and something has to add it, or the pick silently uses the system picker.");
        }
    }
}
