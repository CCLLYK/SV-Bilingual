using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.BellsAndWhistles;

namespace BilingualSubtitle;

/// <summary>
/// v0.5.2 头顶气泡叠加管线（用户选定方案：叠加式——英文原位显示，中文画在正上方）。
///
/// 气泡链路（调研记录）：
///   事件命令 textAboveHead（Event.cs:799）/ 商店迎客（GameLocation SpeechBubbles）等
///   → NPC.showTextAboveHead（NPC.cs:1391，内部 applyGenderSwitchBlocks）→ textAboveHead 字段
///   → NPC.draw 内 SpriteText.drawStringWithScrollCenteredAt 原位画英文（NPC.cs:5488）。
///
/// 实现：单个 NPC.draw postfix——反射读气泡状态（textAboveHeadTimer/Alpha/Color/Text，
/// 均为 protected 字段），文本按提取器 clean_text 同款规则清理后查翻译，
/// 中文画在英文气泡正上方，alpha/颜色与英文同步渐隐。无翻译时英文原样（静默回退）。
///
/// 边界：
///   - 祝尼魔（Junimo）的气泡是独立入口（直接设字段、独立 draw），本 patch 不覆盖（用户决策：后续再说）
///   - style 0 的 ±1px 随机抖动与 Birdie 专用偏移不复现（误差肉眼不可见）
///   - NPC.draw prefix/finalizer 不切字体：中文由 postfix 在自身 FontCache 快照内绘制，
///     原版 draw 里的英文渲染不受影响
/// </summary>
internal static class NPCPatches
{
    private static IMonitor _monitor = null!;
    private static TranslationService? _translations;

    // textAboveHead 系列字段均为 protected（NPC.cs:152-157），Harmony 反射访问并缓存 FieldInfo。
    // 每帧每 NPC 只读一次 timer（无气泡时立即返回），开销微秒级。
    private static readonly FieldInfo TimerField = AccessTools.Field(typeof(NPC), "textAboveHeadTimer");
    private static readonly FieldInfo AlphaField = AccessTools.Field(typeof(NPC), "textAboveHeadAlpha");
    private static readonly FieldInfo ColorField = AccessTools.Field(typeof(NPC), "textAboveHeadColor");
    private static readonly FieldInfo TextField = AccessTools.Field(typeof(NPC), "textAboveHead");

    // 查询缓存：清理后的英文文本 → 中文译文（null = 无翻译，避免每帧重复查表）
    private sealed class BubbleState
    {
        public string? LastClean;
        public string? Zh;
    }

    private static readonly ConditionalWeakTable<NPC, BubbleState> _bubbleStates = new();

    // 查询侧清理（与提取器 clean_text 严格镜像，见 tools/extract_translations.py）：
    //   1. #$...# 引用/响应命令 → 删除
    //   2. $xxx 表情/数字标记（$h $s $7…）→ 删除
    //   3. %xxx 命令 → 删除，但保留占位符白名单（气泡里 @ 由引擎替换、%farm 等保留）
    private static readonly Regex HashCmd = new(@"#\$\\w+(?:\\s+[^\\s#]+)*#");
    private static readonly Regex DollarCmd = new(@"\$[a-zA-Z0-9]+");
    private static readonly Regex PercentCmd = new(@"%(?!spouse|farm|time|kid1|kid2|firstnameletter|favorite)[a-zA-Z0-9]+");

    private static string CleanForLookup(string text)
    {
        text = HashCmd.Replace(text, "");
        text = DollarCmd.Replace(text, "");
        text = PercentCmd.Replace(text, "");
        return text.Trim();
    }

    internal static void Initialize(IMonitor monitor, TranslationService translations)
    {
        _monitor = monitor;
        _translations = translations;
    }

    internal static void Draw_Postfix(NPC __instance, SpriteBatch b)
    {
        try
        {
            var timer = TimerField.GetValue(__instance) as int? ?? 0;
            if (timer <= 0)
                return;
            var text = TextField.GetValue(__instance) as string;
            if (string.IsNullOrEmpty(text))
                return;

            string clean = CleanForLookup(text);
            if (clean.Length == 0)
                return;

            var state = _bubbleStates.GetOrCreateValue(__instance);
            if (state.LastClean != clean)
            {
                state.LastClean = clean;
                string? zh = _translations?.GetBubbleText(clean);
                if (zh != null && _translations != null)
                {
                    // 气泡译文里的 @ %farm 等占位符替换为实际值（与对话管线同规则）；
                    // GetBubbleText 内部已做反向替换（显示文本里的玩家名 → @ 再查表），
                    // 带参模板骨架命中后 {0}/{1} 由 ApplyPlaceholders 按语义替换。
                    zh = _translations.ApplyPlaceholders(zh);
                }
                state.Zh = string.IsNullOrEmpty(zh) ? null : zh;
                _monitor.Log($"[bubble] {__instance.displayName}: {clean} → {state.Zh ?? "(无翻译)"}", LogLevel.Debug);
            }
            var zhText = state.Zh;
            if (string.IsNullOrEmpty(zhText))
                return; // 无翻译：英文原样，静默回退

            var alpha = Convert.ToSingle(AlphaField.GetValue(__instance) ?? 1f);
            if (alpha <= 0f)
                return; // 已完全淡出
            var color = ColorField.GetValue(__instance) as Color?;

            // 复现原版坐标计算（NPC.cs:5473-5487；style 0 抖动与 Birdie 偏移忽略，误差 ≤1px）
            Point standingPixel = __instance.StandingPixel;
            Vector2 local = Game1.GlobalToLocal(new Vector2(
                standingPixel.X,
                standingPixel.Y - __instance.Sprite.SpriteHeight * 4 - 64 + __instance.yJumpOffset));
            Point tile = __instance.TilePoint;
            float layerDepth = tile.Y * 64f / 10000f + 0.001f + tile.X / 10000f;

            if (!FontCache.IsLoaded)
                FontCache.Load();

            // 中文画在英文气泡正上方（间距 8px），水平居中方式、alpha、颜色、深度与英文一致
            var snap = FontCache.SaveAndApply();
            try
            {
                int zhHeight = SpriteText.getHeightOfString(zhText, 1600);
                SpriteText.drawStringWithScrollCenteredAt(
                    b, zhText, (int)local.X, (int)local.Y - zhHeight - 8, "", alpha, color, 1, layerDepth);
            }
            finally
            {
                FontCache.Restore(snap);
            }
        }
        catch (Exception ex)
        {
            _monitor.Log($"NPCPatches Draw_Postfix 失败：\n{ex}", LogLevel.Error);
        }
    }
}
