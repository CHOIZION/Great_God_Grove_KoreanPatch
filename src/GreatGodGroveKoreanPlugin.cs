using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace GreatGodGroveKorean
{
    [BepInPlugin("com.greatgodgrove.korean", "Great God Grove Korean Patch", "1.0.4")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static Plugin Instance;

        internal static ConfigEntry<bool> CfgEnablePatch;
        internal static ConfigEntry<bool> CfgEnablePoCTestMode;
        internal static ConfigEntry<bool> CfgForceKoreanPrimaryFont;
        internal static ConfigEntry<float> CfgKoreanFontScale;
        internal static ConfigEntry<string> CfgFontFileName;
        internal static ConfigEntry<string> CfgFallbackFontFileName;

        internal static Font KoreanUnityFont;
        internal static Font KoreanTmpSourceFont;
        internal static Font KoreanTmpFallbackSourceFont;
        internal static TMP_FontAsset KoreanTmpFont;
        internal static TMP_FontAsset KoreanTmpFallbackFont;
        internal static Material KoreanTmpShadowMaterial;
        internal static string PluginRootDir;

        // ==================== TRANSLATION TABLES ====================
        // DialogueGraph exact key: "graphName|nodeCount|nodeIdx|en" -> ko
        internal static readonly Dictionary<string, string> DialogueExactMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // DialogueGraph unambiguous fallback key: "graphName|nodeCount|nodeIdx" -> ko
        internal static readonly Dictionary<string, string> DialogueFallbackMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // Character names: en -> ko
        internal static readonly Dictionary<string, string> CharNameMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // Item display names: en -> ko (fodder.id is NEVER touched!)
        internal static readonly Dictionary<string, string> ItemNameMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // Area display names: en -> ko
        internal static readonly Dictionary<string, string> AreaNameMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // Letters by index ("0".."4") and exact text
        internal static readonly Dictionary<string, string> LetterIndexMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static readonly Dictionary<string, string> LetterExactMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // Video / Credits captions: TextAsset.name -> full reconstructed SRT / CREDITS_TC string
        internal static readonly Dictionary<string, string> CaptionAssetMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // Settings by prefName and display/option/tab label
        internal static readonly Dictionary<string, string> SettingsPrefMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static readonly Dictionary<string, string> SettingsLabelMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // Credits by line index, title, and character name
        internal static readonly Dictionary<string, string> CreditsIdxTitleMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static readonly Dictionary<string, string> CreditsTitleMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static readonly Dictionary<string, string> CreditsNameMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // UI template replacement values (TMP_SetTextFromTemplate) & direct static TMP_Text / UI.Text
        internal static readonly Dictionary<string, string> UiTemplateMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static readonly Dictionary<string, string> UiExactMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // Control action names (for RebindsPanel overlay)
        internal static readonly Dictionary<string, string> ControlActionMap = new Dictionary<string, string>(StringComparer.Ordinal);

        // Cached reflection fields & instance guards
        internal static readonly FieldInfo FieldDialogueGraphNodes =
            typeof(DialogueGraph.DialogueGraph_SO).GetField("nodes", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        internal static readonly FieldInfo FieldLetterDisplayLetters =
            typeof(LetterDisplay).GetField("letters", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        internal static readonly FieldInfo FieldClosedCaptionerTextAsset =
            typeof(ClosedCaptioner).GetField("SRT_textAsset", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        // Note: NEVER cache ScriptableObject assets (DialogueGraph_SO, TMP_FontAsset, SO_CreditsContent) by GetInstanceID()!
        // Unity unloads unused ScriptableObjects on scene transitions and reloads them from disk with fresh English text
        // while reusing the EXACT SAME GetInstanceID(). Always inspect live state instead.

        private const string RebindPrefixEn = "rebinding \n<size=0.5em> </size>\n<size=1.2em>\"";
        private const string RebindSuffixEn = "\"</size>\n<size=0.5em> </size>\nWaiting for input...";
        private const string RebindPrefixKo = "키 변경 중 \n<size=0.5em> </size>\n<size=1.2em>\"";
        private const string RebindSuffixKo = "\"</size>\n<size=0.5em> </size>\n입력을 기다리는 중...";

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            PluginRootDir = Path.GetDirectoryName(Info.Location);

            CfgEnablePatch = Config.Bind("General", "EnablePatch", true, "Enable Great God Grove Korean Patch.");
            CfgEnablePoCTestMode = Config.Bind("General", "EnablePoCTestMode", false, "Debug PoC mode: also load poc_test.json if present (keep false for full patch).");
            CfgForceKoreanPrimaryFont = Config.Bind("Font", "ForceKoreanPrimaryFont", false, "Option A (false): Keep original English GODFONTA and use Korean font as TMP Fallback. Option B (true): Force Korean font as primary for all TMP_Text.");
            CfgKoreanFontScale = Config.Bind("Font", "KoreanFontScale", 1.0f, "Scale multiplier for Korean fallback glyphs relative to original English font (e.g. 0.95 or 1.05).");
            CfgFontFileName = Config.Bind("Font", "FontFileName", "HakgyoansimDunggeunmiso-B.ttf", "Primary TTF/OTF font file inside fonts/ subfolder.");
            CfgFallbackFontFileName = Config.Bind("Font", "FallbackFontFileName", "CookieRun_Bold.ttf", "Secondary full-11,172-Hangul TTF fallback inside fonts/ subfolder for rare syllables.");

            if (!CfgEnablePatch.Value)
            {
                Log.LogInfo("Great God Grove Korean Patch is disabled via config.");
                return;
            }

            LoadKoreanFonts();
            LoadTranslations();

            try
            {
                var harmony = new Harmony("com.greatgodgrove.korean");
                harmony.PatchAll(Assembly.GetExecutingAssembly());
                int patchedMethods = 0;
                foreach (var m in harmony.GetPatchedMethods()) patchedMethods++;
                Log.LogInfo("Harmony patched " + patchedMethods + " methods successfully.");
            }
            catch (Exception ex)
            {
                Log.LogError("Harmony PatchAll failed: " + ex);
            }

            SceneManager.sceneLoaded += OnSceneLoaded;

            Log.LogInfo("Great God Grove Korean Patch v1.0.4 initialized! Option=" +
                (CfgForceKoreanPrimaryFont.Value ? "B (Unified Primary)" : "A (TMP Fallback)") +
                " | Dialogue=" + DialogueExactMap.Count +
                " | CharNames=" + CharNameMap.Count +
                " | Items=" + ItemNameMap.Count +
                " | Areas=" + AreaNameMap.Count +
                " | Letters=" + LetterIndexMap.Count +
                " | Captions=" + CaptionAssetMap.Count +
                " | Settings=" + SettingsPrefMap.Count + "/" + SettingsLabelMap.Count +
                " | Credits=" + CreditsIdxTitleMap.Count + "/" + CreditsNameMap.Count +
                " | UI=" + UiTemplateMap.Count + "/" + UiExactMap.Count);
        }

        private void Start()
        {
            ApplyFontsToAllLoadedAssets();
            ApplyTranslationsToCurrentScene();
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            Log.LogInfo("Scene loaded: " + scene.name);
            ApplyFontsToAllLoadedAssets();
            ApplyTranslationsToCurrentScene();
        }

        private TMP_FontAsset BuildDynamicTmpFont(string fontPath, out Font sourceFont)
        {
            sourceFont = null;
            if (!File.Exists(fontPath)) return null;

            sourceFont = new Font(fontPath);
            sourceFont.name = Path.GetFileNameWithoutExtension(fontPath);
            DontDestroyOnLoad(sourceFont);

            var tmp = TMP_FontAsset.CreateFontAsset(
                sourceFont,
                90,
                9,
                GlyphRenderMode.SDFAA,
                1024,
                1024,
                AtlasPopulationMode.Dynamic,
                true
            );
            if (tmp == null) return null;

            tmp.name = sourceFont.name + " SDF";
            tmp.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(tmp);

            if (Math.Abs(CfgKoreanFontScale.Value - 1.0f) > 0.001f)
            {
                var fi = tmp.faceInfo;
                fi.scale = fi.scale * CfgKoreanFontScale.Value;
                tmp.faceInfo = fi;
            }
            return tmp;
        }

        private void LoadKoreanFonts()
        {
            try
            {
                string fontsDir = Path.Combine(PluginRootDir, "fonts");
                string fontPath = Path.Combine(fontsDir, CfgFontFileName.Value);
                string fbPath = Path.Combine(fontsDir, CfgFallbackFontFileName.Value);

                if (!File.Exists(fontPath))
                {
                    Log.LogError("Korean font file not found: " + fontPath);
                    return;
                }

                // 1. Build TMP_FontAsset pair: Primary (clean-cmap Hakgyoansim) + Secondary (full 11,172 CookieRun Bold)
                KoreanTmpFont = BuildDynamicTmpFont(fontPath, out KoreanTmpSourceFont);
                if (KoreanTmpFont == null)
                {
                    Log.LogError("TMP_FontAsset.CreateFontAsset returned null for " + fontPath);
                    return;
                }

                if (File.Exists(fbPath))
                {
                    KoreanTmpFallbackFont = BuildDynamicTmpFont(fbPath, out KoreanTmpFallbackSourceFont);
                    if (KoreanTmpFallbackFont != null)
                    {
                        if (KoreanTmpFont.fallbackFontAssetTable == null)
                            KoreanTmpFont.fallbackFontAssetTable = new List<TMP_FontAsset>();
                        if (!KoreanTmpFont.fallbackFontAssetTable.Contains(KoreanTmpFallbackFont))
                            KoreanTmpFont.fallbackFontAssetTable.Add(KoreanTmpFallbackFont);
                        Log.LogInfo("Loaded secondary 11,172-Hangul TMP fallback font: " + KoreanTmpFallbackFont.name);
                    }
                }

                // 2. Build shared TMP shadow material for mirrored legacy UI.Text (GOD_Nametag & Inventory Item Labels)
                // Unity's legacy Font.CreateDynamicFontFromOSFont ignores private unregistered TTF files and falls back to Malgun Gothic.
                // Instead, we mirror legacy UI.Text onto a child TextMeshProUGUI using our real KoreanTmpFont (Hakgyoansim + CookieRun)
                // while keeping the legacy UI.Text invisible (via BaseMeshEffect) purely for ContentSizeFitter/HorizontalLayoutGroup metrics!
                if (KoreanTmpFont.material != null)
                {
                    KoreanTmpShadowMaterial = new Material(KoreanTmpFont.material);
                    KoreanTmpShadowMaterial.name = KoreanTmpFont.name + " LegacyMirror ShadowMat";
                    KoreanTmpShadowMaterial.EnableKeyword("UNDERLAY_ON");
                    KoreanTmpShadowMaterial.SetColor("_UnderlayColor", new Color(0f, 0f, 0f, 0.50f));
                    KoreanTmpShadowMaterial.SetFloat("_UnderlayOffsetX", -0.25f);
                    KoreanTmpShadowMaterial.SetFloat("_UnderlayOffsetY", -0.55f);
                    KoreanTmpShadowMaterial.SetFloat("_UnderlayDilate", 0.20f);
                    KoreanTmpShadowMaterial.SetFloat("_UnderlaySoftness", 0.10f);
                    KoreanTmpShadowMaterial.hideFlags = HideFlags.HideAndDontSave;
                    DontDestroyOnLoad(KoreanTmpShadowMaterial);
                }

                // 3. Create OS dynamic font strictly for legacy UI.Text layout measurement (preferredWidth/Height) & null-safe fallback
                KoreanUnityFont = Font.CreateDynamicFontFromOSFont(
                    new string[] { "Malgun Gothic Bold", "Malgun Gothic" },
                    32
                );
                if (KoreanUnityFont != null)
                {
                    DontDestroyOnLoad(KoreanUnityFont);
                    Log.LogInfo("Created legacy UI.Text layout font: " + KoreanUnityFont.name +
                        " (visual rendering delegated to KoreanTmpFont mirror: " + KoreanTmpFont.name + ")");
                }

                Log.LogInfo("Successfully loaded Korean TMP font from disk: " + fontPath + " -> " + KoreanTmpFont.name);
            }
            catch (Exception ex)
            {
                Log.LogError("Failed to load Korean font: " + ex);
            }
        }

        internal static bool EnsureTmpFallback(TMP_FontAsset fa)
        {
            if (fa == null || KoreanTmpFont == null || fa == KoreanTmpFont || fa == KoreanTmpFallbackFont) return false;

            if (fa.fallbackFontAssetTable == null)
                fa.fallbackFontAssetTable = new List<TMP_FontAsset>();

            bool changed = false;
            if (!fa.fallbackFontAssetTable.Contains(KoreanTmpFont))
            {
                fa.fallbackFontAssetTable.Insert(0, KoreanTmpFont);
                changed = true;
            }
            if (KoreanTmpFallbackFont != null && !fa.fallbackFontAssetTable.Contains(KoreanTmpFallbackFont))
            {
                int idx = fa.fallbackFontAssetTable.IndexOf(KoreanTmpFont);
                fa.fallbackFontAssetTable.Insert(idx >= 0 ? idx + 1 : 0, KoreanTmpFallbackFont);
                changed = true;
            }
            return changed;
        }

        internal static void ApplyFontsToAllLoadedAssets()
        {
            if (KoreanTmpFont == null) return;

            try
            {
                // 1. Enable modern Hangul line breaking rules in TMP_Settings
                if (TMP_Settings.instance != null)
                {
                    TMP_Settings.useModernHangulLineBreakingRules = true;

                    var globalFallbacks = TMP_Settings.fallbackFontAssets;
                    if (globalFallbacks != null)
                    {
                        if (!globalFallbacks.Contains(KoreanTmpFont))
                        {
                            globalFallbacks.Insert(0, KoreanTmpFont);
                            Log.LogInfo("Registered KoreanTmpFont into TMP_Settings.fallbackFontAssets (index 0).");
                        }
                        if (KoreanTmpFallbackFont != null && !globalFallbacks.Contains(KoreanTmpFallbackFont))
                        {
                            int idx = globalFallbacks.IndexOf(KoreanTmpFont);
                            globalFallbacks.Insert(idx >= 0 ? idx + 1 : 0, KoreanTmpFallbackFont);
                            Log.LogInfo("Registered KoreanTmpFallbackFont into TMP_Settings.fallbackFontAssets (index " + (idx >= 0 ? idx + 1 : 0) + ").");
                        }
                    }
                }

                // 2. Register into every loaded TMP_FontAsset's fallback table (Option A)
                var allTmpFonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                int addedCount = 0;
                for (int i = 0; i < allTmpFonts.Length; i++)
                {
                    if (EnsureTmpFallback(allTmpFonts[i]))
                        addedCount++;
                }

                if (addedCount > 0)
                    Log.LogInfo("Added KoreanTmpFont fallback to " + addedCount + " TMP_FontAssets.");

                // 3. If Option B is enabled, swap primary font on active TMP_Text components
                if (CfgForceKoreanPrimaryFont.Value)
                {
                    var allTmpTexts = Resources.FindObjectsOfTypeAll<TMP_Text>();
                    for (int i = 0; i < allTmpTexts.Length; i++)
                    {
                        var tt = allTmpTexts[i];
                        if (tt != null && tt.font != KoreanTmpFont)
                            tt.font = KoreanTmpFont;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.LogError("Error in ApplyFontsToAllLoadedAssets: " + ex);
            }
        }

        internal static string NormalizeGraphName(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return string.Empty;
            if (rawName.EndsWith("(Clone)", StringComparison.Ordinal))
                return rawName.Substring(0, rawName.Length - 7).TrimEnd();
            return rawName;
        }

        internal static void EnsureDialogueNodePatched(DialogueGraph.DialogueGraph_SO dg, int index)
        {
            if (dg == null || FieldDialogueGraphNodes == null) return;
            var nodes = FieldDialogueGraphNodes.GetValue(dg) as DialogueGraph.Dialogue_Node[];
            if (nodes == null || index < 0 || index >= nodes.Length) return;

            var node = nodes[index];
            if (node == null || node.Text == null || node.Text.Length == 0) return;
            string cur = node.Text[0];
            if (string.IsNullOrEmpty(cur) || IsSentinelString(cur) || ContainsKorean(cur)) return;

            int patched = PatchDialogueGraph(dg);
            if (patched > 0)
                Log.LogInfo("Patched DialogueGraph on demand: " + dg.name + " (" + patched + " nodes).");
        }

        internal static int PatchDialogueGraph(DialogueGraph.DialogueGraph_SO dg)
        {
            if (dg == null || FieldDialogueGraphNodes == null) return 0;

            var nodes = FieldDialogueGraphNodes.GetValue(dg) as DialogueGraph.Dialogue_Node[];
            if (nodes == null) return 0;

            string gName = NormalizeGraphName(dg.name);
            int nc = nodes.Length;
            int patched = 0;
            for (int ni = 0; ni < nc; ni++)
            {
                var node = nodes[ni];
                if (node == null || node.Text == null || node.Text.Length == 0) continue;
                string en = node.Text[0];
                if (string.IsNullOrEmpty(en) || IsSentinelString(en) || ContainsKorean(en)) continue;

                string ko;
                string exactKey = gName + "|" + nc + "|" + ni + "|" + en;
                if (DialogueExactMap.TryGetValue(exactKey, out ko) && !string.IsNullOrEmpty(ko))
                {
                    if (!string.Equals(en, ko, StringComparison.Ordinal))
                    {
                        node.Text[0] = ko;
                        patched++;
                    }
                }
                else
                {
                    string fbKey = gName + "|" + nc + "|" + ni;
                    if (DialogueFallbackMap.TryGetValue(fbKey, out ko) && !string.IsNullOrEmpty(ko))
                    {
                        if (!string.Equals(en, ko, StringComparison.Ordinal))
                        {
                            node.Text[0] = ko;
                            patched++;
                        }
                    }
                }
            }

            return patched;
        }

        internal static void PatchLetterDisplay(LetterDisplay ld)
        {
            if (ld == null || FieldLetterDisplayLetters == null) return;

            var letters = FieldLetterDisplayLetters.GetValue(ld) as LetterDisplay.LetterContents[];
            if (letters != null)
            {
                int patched = 0;
                for (int i = 0; i < letters.Length; i++)
                {
                    var lc = letters[i];
                    if (lc == null) continue;
                    if (lc.font != null)
                        EnsureTmpFallback(lc.font);
                    if (!string.IsNullOrEmpty(lc.letterText) && ContainsKorean(lc.letterText)) continue;

                    string ko;
                    if (!string.IsNullOrEmpty(lc.letterText) && LetterExactMap.TryGetValue(lc.letterText, out ko) && !string.IsNullOrEmpty(ko))
                    {
                        lc.letterText = ko;
                        patched++;
                    }
                    else if (LetterIndexMap.TryGetValue(i.ToString(), out ko) && !string.IsNullOrEmpty(ko))
                    {
                        lc.letterText = ko;
                        patched++;
                    }
                }
                if (patched > 0)
                    Log.LogInfo("Patched " + patched + " letters in LetterDisplay.");
            }
        }

        internal static void PatchCreditsContent(SO_CreditsContent content)
        {
            if (content == null || content.lines == null) return;

            int patchedTitles = 0;
            int patchedNames = 0;
            for (int i = 0; i < content.lines.Length; i++)
            {
                var line = content.lines[i];
                if (line == null) continue;

                if (string.IsNullOrEmpty(line.Title) || !ContainsKorean(line.Title))
                {
                    string koTitle;
                    if (!string.IsNullOrEmpty(line.Title) && CreditsTitleMap.TryGetValue(line.Title, out koTitle) && !string.IsNullOrEmpty(koTitle))
                    {
                        line.Title = koTitle;
                        patchedTitles++;
                    }
                    else if (CreditsIdxTitleMap.TryGetValue(i.ToString(), out koTitle) && !string.IsNullOrEmpty(koTitle) && !string.Equals(line.Title, koTitle, StringComparison.Ordinal))
                    {
                        line.Title = koTitle;
                        patchedTitles++;
                    }
                }

                if (line.Names != null)
                {
                    for (int j = 0; j < line.Names.Length; j++)
                    {
                        string enName = line.Names[j];
                        if (string.IsNullOrEmpty(enName) || ContainsKorean(enName)) continue;
                        string koName;
                        if (CreditsNameMap.TryGetValue(enName, out koName) && !string.IsNullOrEmpty(koName))
                        {
                            line.Names[j] = koName;
                            patchedNames++;
                        }
                    }
                }
            }

            if (patchedTitles > 0 || patchedNames > 0)
                Log.LogInfo("Patched Credits asset: " + patchedTitles + " titles, " + patchedNames + " names.");
        }

        internal static void ApplyTranslationsToCurrentScene()
        {
            try
            {
                // 1. Eagerly patch all currently loaded DialogueGraph_SO assets
                if (DialogueExactMap.Count > 0)
                {
                    var graphs = Resources.FindObjectsOfTypeAll<DialogueGraph.DialogueGraph_SO>();
                    int totalPatched = 0;
                    for (int g = 0; g < graphs.Length; g++)
                        totalPatched += PatchDialogueGraph(graphs[g]);
                    if (totalPatched > 0)
                        Log.LogInfo("Eagerly patched " + totalPatched + " DialogueGraph nodes on scene load.");
                }

                // 2. Patch any active LetterDisplay in scene
                var letterDisplays = UnityEngine.Object.FindObjectsOfType<LetterDisplay>(true);
                for (int i = 0; i < letterDisplays.Length; i++)
                    PatchLetterDisplay(letterDisplays[i]);

                // 3. Patch static TMP_Text components in scene (including inactive UI like menus!)
                if (UiExactMap.Count > 0)
                {
                    var texts = UnityEngine.Object.FindObjectsOfType<TMP_Text>(true);
                    int patchedTmp = 0;
                    for (int i = 0; i < texts.Length; i++)
                    {
                        var t = texts[i];
                        if (t == null || string.IsNullOrEmpty(t.text)) continue;
                        if (IsKeycapBindingText(t)) continue;
                        string ko;
                        if (TryTranslateDirectUi(t.text, out ko))
                        {
                            t.text = ko;
                            t.ForceMeshUpdate(true, true);
                            patchedTmp++;
                        }
                    }
                    if (patchedTmp > 0)
                        Log.LogInfo("Patched " + patchedTmp + " static scene TMP_Text objects.");
                }

                // 4. Patch legacy UI.Text components (ensure Korean font)
                var uiTexts = UnityEngine.Object.FindObjectsOfType<Text>(true);
                for (int i = 0; i < uiTexts.Length; i++)
                {
                    var ut = uiTexts[i];
                    if (ut == null || string.IsNullOrEmpty(ut.text)) continue;
                    string ko;
                    if (TryTranslateDirectUi(ut.text, out ko))
                        ut.text = ko;
                    EnsureUiTextKoreanFont(ut, ut.text);
                }
            }
            catch (Exception ex)
            {
                Log.LogError("Error in ApplyTranslationsToCurrentScene: " + ex);
            }
        }

        internal static bool IsSentinelString(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            string tr = s.Trim();
            return tr == "_LASTCONSUMEDMESSAGE" || tr == "_LASTCONSUMEDMESSAGE_LAUNDER" || tr.StartsWith("_LASTCONSUMED", StringComparison.Ordinal);
        }

        internal static bool ContainsKorean(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= '\uAC00' && c <= '\uD7A3') || (c >= '\u3130' && c <= '\u318F') || (c >= '\u1100' && c <= '\u11FF'))
                    return true;
            }
            return false;
        }

        internal static void EnsureUiTextKoreanFont(Text uiText, string value)
        {
            if (uiText == null) return;
            bool hasKorean = ContainsKorean(value);
            var existingMirror = uiText.GetComponent<LegacyTextTmpMirror>();

            if (hasKorean)
            {
                // Keep legacy UI.Text measuring Korean glyph metrics accurately for ContentSizeFitter/LayoutGroup
                if (KoreanUnityFont != null)
                {
                    if (uiText.font != KoreanUnityFont)
                    {
                        uiText.font = KoreanUnityFont;
                        uiText.material = KoreanUnityFont.material;
                    }
                    int reqSize = uiText.fontSize > 0 ? uiText.fontSize : 24;
                    KoreanUnityFont.RequestCharactersInTexture(value, reqSize, uiText.fontStyle);
                }

                // Render the visible text via child TextMeshProUGUI using our real rounded KoreanTmpFont!
                if (KoreanTmpFont != null)
                {
                    if (existingMirror == null)
                        existingMirror = uiText.gameObject.AddComponent<LegacyTextTmpMirror>();
                    existingMirror.AttachAndSync(uiText, value);
                }
            }
            else if (existingMirror != null)
            {
                existingMirror.SyncText(value ?? string.Empty);
            }
        }

        internal static bool IsKeycapBindingText(TMP_Text t)
        {
            if (t == null) return false;
            string n = t.name;
            if (n == "BindingText" || n == "AlternateBindingText" || n == "Key" || n == "PromptText")
                return true;
            if (t.GetComponentInParent<ButtonPromptIndicator>() != null)
                return true;
            var cb = t.GetComponentInParent<PlayerSettings.PlayerSettingsRef_ControlBinding>();
            if (cb != null && t.GetComponent<TMP_SetTextFromTemplate>() == null)
                return true;
            return false;
        }

        internal static bool TryTranslateCharName(string input, out string output)
        {
            output = null;
            if (string.IsNullOrEmpty(input) || input == "null") return false;
            if (CharNameMap.TryGetValue(input, out output) && !string.IsNullOrEmpty(output))
                return true;

            if (input.EndsWith(":", StringComparison.Ordinal))
            {
                string bare = input.Substring(0, input.Length - 1);
                if (CharNameMap.TryGetValue(bare, out output) && !string.IsNullOrEmpty(output))
                {
                    output = output + ":";
                    return true;
                }
            }
            return false;
        }

        internal static bool TryTranslateAreaName(string input, out string output)
        {
            output = null;
            if (string.IsNullOrEmpty(input)) return false;
            return AreaNameMap.TryGetValue(input, out output) && !string.IsNullOrEmpty(output);
        }

        internal static bool TryTranslateDirectUi(string input, out string output)
        {
            output = null;
            if (string.IsNullOrEmpty(input) || IsSentinelString(input) || ContainsKorean(input))
                return false;

            // 1. Dynamic rebind overlay string from RebindsPanel::OnRebindStarted
            if (input.StartsWith(RebindPrefixEn, StringComparison.Ordinal) && input.EndsWith(RebindSuffixEn, StringComparison.Ordinal))
            {
                int innerLen = input.Length - RebindPrefixEn.Length - RebindSuffixEn.Length;
                if (innerLen >= 0)
                {
                    string action = input.Substring(RebindPrefixEn.Length, innerLen);
                    string koAction;
                    if (!ControlActionMap.TryGetValue(action, out koAction) && !ControlActionMap.TryGetValue(action.Trim(), out koAction))
                        koAction = action;
                    output = RebindPrefixKo + koAction + RebindSuffixKo;
                    return true;
                }
            }

            // 2. Exact match in UiExactMap
            if (UiExactMap.TryGetValue(input, out output) && !string.IsNullOrEmpty(output))
                return true;

            return false;
        }

        internal static bool TryTranslateTemplateArg(string input, out string output)
        {
            output = null;
            if (string.IsNullOrEmpty(input) || IsSentinelString(input) || ContainsKorean(input))
                return false;

            // 1. Exact lookup
            if (UiTemplateMap.TryGetValue(input, out output) && !string.IsNullOrEmpty(output))
                return true;

            // 2. Trimmed lookup (catches "Fire " from ControlBinding when bindingName is "")
            string trimmed = input.Trim();
            if (trimmed.Length != input.Length && trimmed.Length > 0)
            {
                if (UiTemplateMap.TryGetValue(trimmed, out output) && !string.IsNullOrEmpty(output))
                    return true;
            }

            // 3. Save slot "Chapter N"
            if (input.StartsWith("Chapter ", StringComparison.Ordinal))
            {
                output = "챕터 " + input.Substring(8);
                return true;
            }

            // 4. Composite save slot "ZoneName - HH:MM"
            int sep = input.IndexOf(" - ", StringComparison.Ordinal);
            if (sep > 0)
            {
                string left = input.Substring(0, sep);
                string koLeft;
                if (AreaNameMap.TryGetValue(left, out koLeft) && !string.IsNullOrEmpty(koLeft))
                {
                    output = koLeft + input.Substring(sep);
                    return true;
                }
            }

            return false;
        }

        private void LoadTranslations()
        {
            string transDir = Path.Combine(PluginRootDir, "translations");
            if (!Directory.Exists(transDir))
            {
                Log.LogWarning("Translations directory not found: " + transDir);
                return;
            }

            // Load main bundle first
            string mainBundle = Path.Combine(transDir, "korean_patch.json");
            if (File.Exists(mainBundle))
            {
                LoadTranslationBundle(mainBundle);
                Log.LogInfo("Loaded main translation bundle: " + mainBundle);
            }

            // Load any extra user override *.json files (skipping main bundle & poc_test.json unless PoC enabled)
            var files = Directory.GetFiles(transDir, "*.json", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
            {
                string fn = Path.GetFileName(files[i]);
                if (string.Equals(fn, "korean_patch.json", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(fn, "poc_test.json", StringComparison.OrdinalIgnoreCase) && !CfgEnablePoCTestMode.Value) continue;
                LoadTranslationBundle(files[i]);
                Log.LogInfo("Loaded extra translation file: " + files[i]);
            }
        }

        private void LoadTranslationBundle(string path)
        {
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var root = MiniJson.Parse(json) as Dictionary<string, object>;
                if (root == null) return;

                MergeDict(root, "dialogue", DialogueExactMap);
                MergeDict(root, "dialogue_fallback", DialogueFallbackMap);
                MergeDict(root, "charnames", CharNameMap);
                MergeDict(root, "items", ItemNameMap);
                MergeDict(root, "areas", AreaNameMap);
                MergeDict(root, "letters", LetterIndexMap);
                MergeDict(root, "letters_exact", LetterExactMap);
                MergeDict(root, "captions", CaptionAssetMap);
                MergeDict(root, "settings_pref", SettingsPrefMap);
                MergeDict(root, "settings_label", SettingsLabelMap);
                MergeDict(root, "credits_idx_title", CreditsIdxTitleMap);
                MergeDict(root, "credits_title", CreditsTitleMap);
                MergeDict(root, "credits_name", CreditsNameMap);
                MergeDict(root, "ui_template", UiTemplateMap);
                MergeDict(root, "ui_exact", UiExactMap);
                MergeDict(root, "control_actions", ControlActionMap);
                // Extra override key compatibility
                MergeDict(root, "exact", UiExactMap);
            }
            catch (Exception ex)
            {
                Log.LogError("Failed to parse translation JSON " + path + ": " + ex);
            }
        }

        private static void MergeDict(Dictionary<string, object> root, string section, Dictionary<string, string> target)
        {
            object obj;
            if (!root.TryGetValue(section, out obj)) return;
            var dict = obj as Dictionary<string, object>;
            if (dict == null) return;
            foreach (var kv in dict)
            {
                var val = kv.Value as string;
                if (!string.IsNullOrEmpty(val))
                    target[kv.Key] = val;
            }
        }
    }

    // ==================== HARMONY PATCHES ====================

    // 1. Lazy + reload-safe DialogueGraph_SO translation (zero-collision key, sentinels preserved!)
    [HarmonyPatch(typeof(DialogueGraph.DialogueGraph_SO), "GetNodeAt", new Type[] { typeof(int) })]
    internal static class Patch_DialogueGraph_GetNodeAt
    {
        private static void Prefix(DialogueGraph.DialogueGraph_SO __instance, int __0)
        {
            Plugin.EnsureDialogueNodePatched(__instance, __0);
        }
    }

    // 2. TMP_SetTextFromTemplate (Pause Menu, Save Slots, Settings Tabs/Labels/Options, Confirmation, Area Names, Control Bindings)
    [HarmonyPatch(typeof(TMP_SetTextFromTemplate), "AssignKeyReplacementPairs", new Type[] { typeof(string[]) })]
    internal static class Patch_TMP_SetTextFromTemplate_Assign
    {
        private static void Prefix(string[] args)
        {
            if (args == null || args.Length < 2) return;
            for (int i = 1; i < args.Length; i += 2)
            {
                string ko;
                if (Plugin.TryTranslateTemplateArg(args[i], out ko))
                    args[i] = ko;
            }
        }
    }

    // 3. Direct TMP_Text.set_text (static UI, Video PLAY, Rebind overlay, dynamic TMP fallback guarantee)
    [HarmonyPatch(typeof(TMP_Text), "set_text")]
    internal static class Patch_TMP_Text_SetText
    {
        private static void Prefix(TMP_Text __instance, ref string value)
        {
            if (!string.IsNullOrEmpty(value) && !Plugin.IsKeycapBindingText(__instance))
            {
                string ko;
                if (Plugin.TryTranslateDirectUi(value, out ko))
                    value = ko;
            }

            if (Plugin.KoreanTmpFont != null && __instance != null && __instance.font != null && __instance.font != Plugin.KoreanTmpFont)
            {
                if (Plugin.CfgForceKoreanPrimaryFont.Value)
                    __instance.font = Plugin.KoreanTmpFont;
                else
                    Plugin.EnsureTmpFallback(__instance.font);
            }
        }
    }

    // 4. Legacy UnityEngine.UI.Text (GOD_Nametag, FodderAnimator.ITEMDATA_labelText)
    internal class HideLegacyTextMesh : BaseMeshEffect
    {
        public bool HideMesh = true;

        public override void ModifyMesh(VertexHelper vh)
        {
            if (HideMesh && vh != null)
                vh.Clear();
        }
    }

    internal class LegacyTextTmpMirror : MonoBehaviour
    {
        private const string MirrorChildName = "__KoreanTMP";

        private Text _sourceText;
        private HideLegacyTextMesh _hider;
        private TextMeshProUGUI _tmp;
        private bool _configuredAfterAwake;
        private string _lastText;
        private Color _lastColor = new Color(-1f, -1f, -1f, -1f);
        private bool _lastEnabled = true;

        public void AttachAndSync(Text source, string textOverride)
        {
            _sourceText = source;
            EnsureMirrorReady();
            SyncText(textOverride);
        }

        private void EnsureMirrorReady()
        {
            if (_sourceText == null)
                _sourceText = GetComponent<Text>();
            if (_sourceText == null || Plugin.KoreanTmpFont == null)
                return;

            // Hide legacy UI.Text (+ any UnityEngine.UI.Shadow on it) without disturbing enabled/color/layout metrics
            var legacyShadows = GetComponents<Shadow>();
            for (int i = 0; i < legacyShadows.Length; i++)
            {
                if (legacyShadows[i] != null && legacyShadows[i].enabled)
                    legacyShadows[i].enabled = false;
            }
            if (_hider == null)
            {
                _hider = GetComponent<HideLegacyTextMesh>();
                if (_hider == null)
                    _hider = gameObject.AddComponent<HideLegacyTextMesh>();
            }
            if (!_hider.HideMesh)
            {
                _hider.HideMesh = true;
                _sourceText.SetVerticesDirty();
            }

            if (_tmp == null)
            {
                Transform existing = transform.Find(MirrorChildName);
                GameObject childGo;
                if (existing != null)
                {
                    childGo = existing.gameObject;
                }
                else
                {
                    childGo = new GameObject(MirrorChildName, typeof(RectTransform));
                    childGo.transform.SetParent(transform, false);
                }

                var rt = childGo.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                rt.localScale = Vector3.one;
                rt.localRotation = Quaternion.identity;

                _tmp = childGo.GetComponent<TextMeshProUGUI>();
                if (_tmp == null)
                    _tmp = childGo.AddComponent<TextMeshProUGUI>();

                _configuredAfterAwake = false;
                ConfigureTmpFromSource();
            }
        }

        private void ConfigureTmpFromSource()
        {
            if (_tmp == null || _sourceText == null || Plugin.KoreanTmpFont == null) return;

            _tmp.font = Plugin.KoreanTmpFont;
            if (Plugin.KoreanTmpShadowMaterial != null)
                _tmp.fontSharedMaterial = Plugin.KoreanTmpShadowMaterial;

            _tmp.fontStyle = FontStyles.Normal; // HakgyoansimDunggeunmiso-B is already Bold
            _tmp.richText = _sourceText.supportRichText;
            _tmp.raycastTarget = false;
            _tmp.maskable = _sourceText.maskable;

            bool isSingleLineOverflow = (_sourceText.horizontalOverflow == HorizontalWrapMode.Overflow);
            if (isSingleLineOverflow)
            {
                // GOD_Nametag (e.g. "하우저 선장"): single-line inside pill sized by ContentSizeFitter
                float targetSize = _sourceText.fontSize > 0 ? _sourceText.fontSize : 200f;
                _tmp.enableWordWrapping = false;
                _tmp.overflowMode = TextOverflowModes.Overflow;
                _tmp.enableAutoSizing = true;
                _tmp.fontSize = targetSize;
                _tmp.fontSizeMin = 20f;
                _tmp.fontSizeMax = targetSize * 1.05f;
                _tmp.alignment = TextAlignmentOptions.Center;
                _tmp.margin = new Vector4(8f, 6f, 8f, 10f);
            }
            else
            {
                // FodderAnimator ItemLabel (e.g. "투하물", "끈적 양동이"): wrapped auto-sized label over item icon
                _tmp.enableWordWrapping = true;
                _tmp.overflowMode = TextOverflowModes.Overflow;
                _tmp.enableAutoSizing = _sourceText.resizeTextForBestFit;
                _tmp.fontSizeMin = Mathf.Max(10f, _sourceText.resizeTextMinSize);
                float maxSz = _sourceText.resizeTextMaxSize > 0 ? _sourceText.resizeTextMaxSize : 72f;
                _tmp.fontSizeMax = Mathf.Min(maxSz, 72f);
                _tmp.fontSize = _sourceText.fontSize > 0 ? _sourceText.fontSize : 23f;
                _tmp.alignment = ConvertAlignment(_sourceText.alignment);
                _tmp.lineSpacing = (_sourceText.lineSpacing - 1f) * 100f;
                _tmp.margin = new Vector4(2f, 2f, 2f, 2f);
            }

            _tmp.color = _sourceText.color;
            _tmp.enabled = _sourceText.enabled;
            _lastColor = _sourceText.color;
            _lastEnabled = _sourceText.enabled;
            _sourceText.SetVerticesDirty();
            _tmp.ForceMeshUpdate(true, true);

            // If created while parent was inactive (e.g. GOD_Nametag.Set sets text BEFORE SetActive(true)),
            // Unity defers child TextMeshProUGUI.Awake() which resets fontSize/fontSizeMax back to 36/72!
            // Only mark finalized once we have configured after activeInHierarchy (Start/LateUpdate).
            if (gameObject.activeInHierarchy && _tmp.gameObject.activeInHierarchy)
                _configuredAfterAwake = true;
        }

        private static TextAlignmentOptions ConvertAlignment(TextAnchor anchor)
        {
            switch (anchor)
            {
                case TextAnchor.UpperLeft:    return TextAlignmentOptions.TopLeft;
                case TextAnchor.UpperCenter:  return TextAlignmentOptions.Top;
                case TextAnchor.UpperRight:   return TextAlignmentOptions.TopRight;
                case TextAnchor.MiddleLeft:   return TextAlignmentOptions.MidlineLeft;
                case TextAnchor.MiddleCenter: return TextAlignmentOptions.Center;
                case TextAnchor.MiddleRight:  return TextAlignmentOptions.MidlineRight;
                case TextAnchor.LowerLeft:    return TextAlignmentOptions.BottomLeft;
                case TextAnchor.LowerCenter:  return TextAlignmentOptions.Bottom;
                case TextAnchor.LowerRight:   return TextAlignmentOptions.BottomRight;
                default:                      return TextAlignmentOptions.Center;
            }
        }

        public void SyncText(string value)
        {
            if (_tmp == null) EnsureMirrorReady();
            if (_tmp == null || _sourceText == null) return;

            string safe = value ?? string.Empty;
            if (!string.Equals(_lastText, safe, StringComparison.Ordinal))
            {
                _tmp.text = safe;
                _lastText = safe;
            }
            if (_sourceText.color != _lastColor)
            {
                _tmp.color = _sourceText.color;
                _lastColor = _sourceText.color;
            }
            if (_sourceText.enabled != _lastEnabled)
            {
                _tmp.enabled = _sourceText.enabled;
                _lastEnabled = _sourceText.enabled;
            }
        }

        private void Start()
        {
            if (!_configuredAfterAwake && _tmp != null && _sourceText != null)
            {
                ConfigureTmpFromSource();
                SyncText(_sourceText.text);
            }
        }

        private void OnEnable()
        {
            if (_sourceText != null)
                SyncText(_sourceText.text);
        }

        private void LateUpdate()
        {
            if (_sourceText == null) return;
            if (!_configuredAfterAwake && _tmp != null)
                ConfigureTmpFromSource();
            SyncText(_sourceText.text);
        }
    }

    [HarmonyPatch(typeof(Text), "set_text")]
    internal static class Patch_UI_Text_SetText
    {
        private static void Prefix(Text __instance, ref string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            string ko;
            if (Plugin.TryTranslateDirectUi(value, out ko))
                value = ko;
            Plugin.EnsureUiTextKoreanFont(__instance, value);
        }
    }

    [HarmonyPatch(typeof(Text), "OnEnable")]
    internal static class Patch_UI_Text_OnEnable
    {
        private static void Postfix(Text __instance)
        {
            if (__instance == null) return;
            Plugin.EnsureUiTextKoreanFont(__instance, __instance.text);
        }
    }

    // 5. Character Names (Overworld DialogueBox + God Realm GOD_Nametag)
    [HarmonyPatch(typeof(CharacterName), "GetCurrentName")]
    internal static class Patch_CharacterName_GetCurrentName
    {
        private static void Postfix(ref string __result)
        {
            string ko;
            if (Plugin.TryTranslateCharName(__result, out ko))
                __result = ko;
        }
    }

    [HarmonyPatch(typeof(GOD_Nametag), "Set", new Type[] { typeof(string), typeof(bool), typeof(bool) })]
    internal static class Patch_GOD_Nametag_Set
    {
        private static void Prefix(ref string __0)
        {
            string ko;
            if (Plugin.TryTranslateCharName(__0, out ko))
                __0 = ko;
        }
    }

    [HarmonyPatch(typeof(DialogueBox), "SetNametag", new Type[] { typeof(bool), typeof(string), typeof(bool) })]
    internal static class Patch_DialogueBox_SetNametag
    {
        private static void Prefix(ref string __1)
        {
            string ko;
            if (Plugin.TryTranslateCharName(__1, out ko))
                __1 = ko;
        }
    }

    // 6. Inventory Item Display Names (fodder.id is NEVER modified!)
    [HarmonyPatch(typeof(FodderAnimator), "SetFodder", new Type[] { typeof(Fodder) })]
    internal static class Patch_FodderAnimator_SetFodder
    {
        private static void Prefix(Fodder __0)
        {
            var item = __0 as ItemData;
            if (item == null || string.IsNullOrEmpty(item.displayName)) return;
            string ko;
            if (Plugin.ItemNameMap.TryGetValue(item.displayName, out ko) && !string.IsNullOrEmpty(ko))
                item.displayName = ko;
        }
    }

    // 7. Letters (LetterDisplay)
    [HarmonyPatch(typeof(LetterDisplay), "Sequence", new Type[] { typeof(int), typeof(bool), typeof(LetterDisplay.AfterLetterAction) })]
    internal static class Patch_LetterDisplay_Sequence
    {
        private static void Prefix(LetterDisplay __instance)
        {
            Plugin.PatchLetterDisplay(__instance);
        }
    }

    // 8. Video & Credits Interlude Subtitles (ClosedCaptioner)
    [HarmonyPatch(typeof(ClosedCaptioner), "AssignAndParse", new Type[] { typeof(TextAsset), typeof(ulong) })]
    internal static class Patch_ClosedCaptioner_AssignAndParse
    {
        private static bool Prefix(ClosedCaptioner __instance, TextAsset __0, ulong __1)
        {
            if (__0 == null) return true;
            string ko;
            if (Plugin.CaptionAssetMap.TryGetValue(__0.name, out ko) && !string.IsNullOrEmpty(ko))
            {
                __instance.AssignAndParse(ko, __1);
                if (Plugin.FieldClosedCaptionerTextAsset != null)
                    Plugin.FieldClosedCaptionerTextAsset.SetValue(__instance, __0);
                return false;
            }
            return true;
        }
    }

    // 9. Area Display Names (SceneTransitionController + UI_AreaNameHandler)
    [HarmonyPatch(typeof(SceneTransitionController), "GetMainSceneDisplayName", new Type[] { typeof(int) })]
    internal static class Patch_SceneTransitionController_GetMainSceneDisplayName
    {
        private static void Postfix(ref string __result)
        {
            string ko;
            if (Plugin.TryTranslateAreaName(__result, out ko))
                __result = ko;
        }
    }

    [HarmonyPatch(typeof(UI_AreaNameHandler), "AlertArea", new Type[] { typeof(string) })]
    internal static class Patch_UI_AreaNameHandler_AlertArea
    {
        private static void Prefix(ref string __0)
        {
            string ko;
            if (Plugin.TryTranslateAreaName(__0, out ko))
                __0 = ko;
        }
    }

    // 10. Save Slot Chapter Formatting
    [HarmonyPatch(typeof(UI_SaveSlotHandler), "GetChapterTextFormatted")]
    internal static class Patch_UI_SaveSlotHandler_GetChapterTextFormatted
    {
        private static void Postfix(ref string __result)
        {
            if (string.IsNullOrEmpty(__result)) return;
            if (__result == "New Game")
                __result = "새 게임";
            else if (__result.StartsWith("Chapter ", StringComparison.Ordinal))
                __result = "챕터 " + __result.Substring(8);
        }
    }

    // 11. Credits Roll Content (SO_CreditsContent)
    [HarmonyPatch(typeof(CreditsHandler), "SetupCreditsContent", new Type[] { typeof(SO_CreditsContent) })]
    internal static class Patch_CreditsHandler_SetupCreditsContent
    {
        private static void Prefix(SO_CreditsContent __0)
        {
            Plugin.PatchCreditsContent(__0);
        }
    }

    // 12. Player Settings Display Names, Control Binding Headers, Special Actions (prefName NEVER touched!)
    [HarmonyPatch(typeof(PlayerSettings.PlayerSettingsRef_), "INITIALIZE", new Type[] { typeof(PlayerSettings.Setting<object>), typeof(Type), typeof(string) })]
    internal static class Patch_PlayerSettingsRef_Initialize
    {
        private static void Prefix(PlayerSettings.Setting<object> __0, ref string __2)
        {
            string ko;
            if (!string.IsNullOrEmpty(__2))
            {
                if (Plugin.SettingsLabelMap.TryGetValue(__2, out ko) && !string.IsNullOrEmpty(ko))
                    __2 = ko;
                return;
            }

            if (__0 != null)
            {
                string pref = __0.prefName();
                if (!string.IsNullOrEmpty(pref) && Plugin.SettingsPrefMap.TryGetValue(pref, out ko) && !string.IsNullOrEmpty(ko))
                {
                    __2 = ko;
                    return;
                }
                string dn = __0.displayName();
                if (!string.IsNullOrEmpty(dn) && Plugin.SettingsLabelMap.TryGetValue(dn, out ko) && !string.IsNullOrEmpty(ko))
                {
                    __2 = ko;
                }
            }
        }
    }

    [HarmonyPatch(typeof(PlayerSettings.PlayerSettingsRef_HEADER), "INITIALIZE_ALTERNATIVE_HEADER", new Type[] { typeof(string) })]
    internal static class Patch_PlayerSettingsRef_Header
    {
        private static void Prefix(ref string __0)
        {
            if (string.IsNullOrEmpty(__0)) return;
            string ko;
            if (Plugin.SettingsLabelMap.TryGetValue(__0, out ko) && !string.IsNullOrEmpty(ko))
                __0 = ko;
        }
    }

    [HarmonyPatch(typeof(PlayerSettings.PlayerSettingsRef_SpecialAction), "SetText", new Type[] { typeof(string) })]
    internal static class Patch_PlayerSettingsRef_SpecialAction
    {
        private static void Prefix(ref string __0)
        {
            string ko;
            if (Plugin.TryTranslateTemplateArg(__0, out ko))
                __0 = ko;
        }
    }

    // ==================== MINIMAL ZERO-DEPENDENCY JSON PARSER ====================
    internal static class MiniJson
    {
        public static object Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            int idx = 0;
            return ParseValue(json, ref idx);
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n' || s[i] == '\uFEFF'))
                i++;
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't' && i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (c == 'f' && i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
            if (c == 'n' && i + 4 <= s.Length && s.Substring(i, 4) == "null") { i += 4; return null; }
            return ParseNumber(s, ref i);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            i++; // skip '{'
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == '}') { i++; break; }
                if (s[i] == ',') { i++; continue; }
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                object val = ParseValue(s, ref i);
                if (key != null) dict[key] = val;
            }
            return dict;
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var list = new List<object>();
            i++; // skip '['
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == ']') { i++; break; }
                if (s[i] == ',') { i++; continue; }
                list.Add(ParseValue(s, ref i));
            }
            return list;
        }

        private static string ParseString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return null;
            i++; // skip '"'
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                int code = Convert.ToInt32(s.Substring(i, 4), 16);
                                sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static object ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && ("-0123456789.eE+".IndexOf(s[i]) >= 0)) i++;
            string raw = s.Substring(start, i - start);
            double d;
            if (double.TryParse(raw, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out d))
                return d;
            return 0;
        }
    }
}
