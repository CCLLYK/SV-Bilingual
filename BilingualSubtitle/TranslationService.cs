using System.Collections.Generic;
using System.Text.RegularExpressions;
using StardewModdingAPI;
using StardewValley;

namespace BilingualSubtitle;

/// <summary>
/// 加载英中对照翻译数据，按英文原文查中文译文。
/// 翻译文件位于 translations/dialogues.json，格式：{ "英文原文": "中文译文" }
/// </summary>
internal class TranslationService
{
    private readonly Dictionary<string, string> _translations = new();
    private readonly Dictionary<string, string> _mailTranslations = new();
    private readonly IMonitor _monitor;

    // 秘密笔记/日记残页（LetterViewerMenu(int) 构造）：key=笔记编号（"1"-"27" 秘密笔记、
    // "1001"-"1011" 海岛日记残页），value=整篇中文正文。%revealtaste 标记已在提取侧剥掉。
    private readonly Dictionary<string, string> _secretNoteTranslations = new();

    // 信纸文本（单参 LetterViewerMenu 的内容来源：失落之书/地图告示/精选信纸）。
    // 与主查询字典分开：带 {0}/{1} 参数的模板走正则骨架匹配（见 GetLetterText）。
    private readonly Dictionary<string, string> _letterTranslations = new();
    private readonly List<KeyValuePair<string, string>> _paramLetterEntries = new();
    private readonly Dictionary<string, Regex> _templateRegexCache = new();

    // 气泡带参模板（v0.5.2：SpeechBubbles 的 {0}=玩家名 {1}=农场名 条目）。
    // 与信纸带参模板同机制（正则骨架匹配），但只服务头顶气泡查询（GetBubbleText），
    // 独立存放避免与信纸骨架互相误命中。
    private readonly List<KeyValuePair<string, string>> _bubbleParamEntries = new();

    public TranslationService(IModHelper helper, IMonitor monitor)
    {
        _monitor = monitor;

        // "英文原文 → 中文译文"文本查询字典：三个数据源先后加载，先到先得（避免同 key 覆盖）。
        // 同一字典被三条管线共用：对话框叠加（含事件 speak/message）、信纸文本查找。
        LoadTextPairs(helper, monitor, "translations/dialogues.json", "对话", _translations);
        LoadTextPairs(helper, monitor, "translations/events.json", "事件", _translations);
        LoadTextPairs(helper, monitor, "translations/strings.json", "字符串表", _translations);

        // 信纸文本（失落之书/地图告示/精选信纸 key；带 {0}/{1} 模板的单独收集）
        var letterData = helper.Data.ReadJsonFile<Dictionary<string, string>>("translations/letter_strings.json");
        if (letterData == null || letterData.Count == 0)
        {
            monitor.Log("未找到信纸文本数据 translations/letter_strings.json。信纸类文本将不显示中文。", LogLevel.Warn);
        }
        else
        {
            foreach (var kv in letterData)
            {
                _letterTranslations[kv.Key] = kv.Value;
                if (kv.Key.Contains('{'))
                    _paramLetterEntries.Add(kv);
            }
            monitor.Log($"已加载 {_letterTranslations.Count} 条信纸文本翻译（带参模板 {_paramLetterEntries.Count} 条）", LogLevel.Info);
        }

        // 气泡带参模板（SpeechBubbles 的 {0}=玩家名 {1}=农场名 条目，供头顶气泡骨架匹配）
        var bubbleData = helper.Data.ReadJsonFile<Dictionary<string, string>>("translations/bubble_templates.json");
        if (bubbleData == null || bubbleData.Count == 0)
        {
            monitor.Log("未找到气泡模板数据 translations/bubble_templates.json（带参气泡将不显示中文）。", LogLevel.Warn);
        }
        else
        {
            foreach (var kv in bubbleData)
                _bubbleParamEntries.Add(kv);
            monitor.Log($"已加载 {_bubbleParamEntries.Count} 条气泡带参模板", LogLevel.Info);
        }

        // 信件翻译：key=mailTitle，value=整封中文正文（含 ^ 换行与 @ 等占位符）
        var mailData = helper.Data.ReadJsonFile<Dictionary<string, string>>("translations/mails.json");
        if (mailData == null || mailData.Count == 0)
        {
            monitor.Log("未找到信件翻译数据 translations/mails.json，或文件为空。信件将不显示中文。", LogLevel.Warn);
        }
        else
        {
            foreach (var kv in mailData)
                _mailTranslations[kv.Key] = kv.Value;
            monitor.Log($"已加载 {_mailTranslations.Count} 封信件翻译", LogLevel.Info);
        }

        // 秘密笔记/日记残页翻译：key=笔记编号，value=整篇中文正文（含 ^ 换行与 @ 占位符）
        var secretNoteData = helper.Data.ReadJsonFile<Dictionary<string, string>>("translations/secret_notes.json");
        if (secretNoteData == null || secretNoteData.Count == 0)
        {
            monitor.Log("未找到秘密笔记翻译数据 translations/secret_notes.json。秘密笔记将不显示中文。", LogLevel.Warn);
        }
        else
        {
            foreach (var kv in secretNoteData)
                _secretNoteTranslations[kv.Key] = kv.Value;
            monitor.Log($"已加载 {_secretNoteTranslations.Count} 条秘密笔记翻译", LogLevel.Info);
        }
    }

    /// <summary>加载 { 英文: 中文 } 对照文件并合并进字典（已存在的 key 不覆盖，先加载的优先）。</summary>
    private void LoadTextPairs(IModHelper helper, IMonitor monitor, string path, string label,
        Dictionary<string, string> target)
    {
        var data = helper.Data.ReadJsonFile<Dictionary<string, string>>(path);
        if (data == null || data.Count == 0)
        {
            monitor.Log($"未找到 {label}翻译数据 {path}，或文件为空。对应内容将只显示英文。", LogLevel.Warn);
            return;
        }

        int added = 0, overlapped = 0;
        foreach (var kv in data)
        {
            if (target.ContainsKey(kv.Key))
            {
                overlapped++;
                continue;
            }
            target[kv.Key] = kv.Value;
            added++;
        }
        monitor.Log($"已加载 {label}翻译 {data.Count} 条（新增 {added}，与已有重叠 {overlapped}）", LogLevel.Info);
    }

    /// <summary>查中文译文，没有匹配返回 null。</summary>
    public string? Get(string? english)
    {
        if (string.IsNullOrEmpty(english)) return null;

        // 先直接查
        if (_translations.TryGetValue(english, out var zh))
            return zh;

        // 反向替换占位符再查
        // 游戏显示时（Dialogue.ReplacePlayerEnteredStrings）把占位符替换成了实际值，
        // 这里把实际值换回占位符，和提取数据的 key 匹配。
        try
        {
            string normalized = english;
            var player = Game1.player;
            if (player != null)
            {
                // @ → 玩家名
                string? pName = player.displayName;
                if (!string.IsNullOrEmpty(pName) && normalized.Contains(pName))
                    normalized = normalized.Replace(pName, "@");

                // %farm → 农场名
                string farm = player.farmName.Value;
                if (!string.IsNullOrEmpty(farm) && normalized.Contains(farm))
                    normalized = normalized.Replace(farm, "%farm");

                // %spouse → 配偶名
                string? spouse = player.spouse;
                if (!string.IsNullOrEmpty(spouse))
                {
                    var npc = Game1.getCharacterFromName<StardewValley.NPC>(spouse);
                    if (npc != null)
                    {
                        string sName = npc.displayName;
                        if (!string.IsNullOrEmpty(sName) && normalized.Contains(sName))
                            normalized = normalized.Replace(sName, "%spouse");
                    }
                }

                // %kid1 / %kid2 → 孩子名
                var kids = player.getChildren();
                for (int i = 0; i < kids.Count && i < 2; i++)
                {
                    string kidName = kids[i].displayName;
                    if (!string.IsNullOrEmpty(kidName) && normalized.Contains(kidName))
                        normalized = normalized.Replace(kidName, i == 0 ? "%kid1" : "%kid2");
                }
            }

            if (normalized != english && _translations.TryGetValue(normalized, out zh))
                return zh;
        }
        catch
        {
            // 反向替换出错不影响游戏，静默跳过
        }

        return null;
    }

    /// <summary>
    /// 信纸文本查找（单参 LetterViewerMenu 专用）：先精确匹配；失败后对带参模板做正则骨架匹配。
    ///
    /// 为什么要正则：模板 {0}（玩家名）、{1}（农场名）注入后，若两个值相同（如都叫 "1"），
    /// 显示文本无法反推哪个位置是哪个占位符——精确匹配必失败。正则把 {0}/{1} 位置匹配为
    /// 任意内容、文本骨架需完整吻合，命中后中文侧由 ApplyPlaceholders 按语义替换。
    /// </summary>
    public string? GetLetterText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        if (_letterTranslations.TryGetValue(text, out var zh))
            return zh;
        foreach (var kv in _paramLetterEntries)
        {
            if (GetTemplateRegex(kv.Key).IsMatch(text))
                return kv.Value;
        }
        return null;
    }

    /// <summary>模板 → 正则：{0}/{1} 变非贪婪捕获，其余字符转义，整串锚定。</summary>
    private Regex GetTemplateRegex(string template)
    {
        if (_templateRegexCache.TryGetValue(template, out var regex))
            return regex;
        string pattern = Regex.Escape(template)
            .Replace("\\{0}", "(.+?)")
            .Replace("\\{1}", "(.+?)");
        regex = new Regex("^" + pattern + "$", RegexOptions.Compiled);
        _templateRegexCache[template] = regex;
        return regex;
    }

    /// <summary>
    /// 占位符正向替换（通用，所有显示管线共用）：{0}/{1}→玩家名/农场名、@→玩家名、
    /// %farm→农场名、%spouse→配偶名、%kid1/%kid2→孩子名，并处理 ^token 性别块。
    /// 中文译文数据里保留这些占位符（与游戏构造英文文本的行为一致），显示前必须替换。
    /// </summary>
    public string ApplyPlaceholders(string zh)
    {
        var player = Game1.player;
        if (player == null)
            return zh;

        // {0}/{1}：带参信纸模板的 LoadString 位置参数（{0}=玩家名、{1}=农场名，
        // 对应 Farm.cs:1126 / GameLocation.cs:10466 的真实调用）
        zh = zh.Replace("{0}", player.Name);
        zh = zh.Replace("{1}", player.farmName.Value);

        // @ → 玩家名
        zh = zh.Replace("@", player.Name);

        // 性别切换块（altTokenOnly:true 只处理 ^token 形式）
        zh = Dialogue.applyGenderSwitch(player.Gender, zh, altTokenOnly: true);

        // %farm → 农场名
        string farm = player.farmName.Value;
        if (!string.IsNullOrEmpty(farm))
            zh = zh.Replace("%farm", farm);

        // %spouse → 配偶名
        string? spouse = player.spouse;
        if (!string.IsNullOrEmpty(spouse))
        {
            var npc = Game1.getCharacterFromName<NPC>(spouse);
            if (npc != null)
                zh = zh.Replace("%spouse", npc.displayName);
        }

        // %kid1 / %kid2 → 孩子名
        var kids = player.getChildren();
        if (kids.Count > 0)
            zh = zh.Replace("%kid1", kids[0].displayName);
        if (kids.Count > 1)
            zh = zh.Replace("%kid2", kids[1].displayName);

        return zh;
    }

    /// <summary>
    /// 按 mailTitle 查整封信的中文译文。返回的文本含占位符（@ %farm %spouse 等），
    /// 调用方在显示前需做正向替换（与游戏构造英文信件时一致）。
    /// 无匹配返回 null。
    /// </summary>
    public string? GetMail(string? mailTitle)
    {
        if (string.IsNullOrEmpty(mailTitle))
            return null;
        return _mailTranslations.TryGetValue(mailTitle, out var zh) ? zh : null;
    }

    /// <summary>
    /// 按编号查秘密笔记/日记残页的中文译文（LetterViewerMenu(int) 构造的 secretNoteIndex）。
    /// 返回的文本含占位符（@ 等），调用方在显示前需做正向替换。
    /// 无匹配返回 null。编号参数与提取数据的 key（"1"、"1001" 等）直接对应。
    /// </summary>
    public string? GetSecretNote(int noteIndex)
    {
        return _secretNoteTranslations.TryGetValue(noteIndex.ToString(), out var zh) ? zh : null;
    }

    /// <summary>
    /// 头顶气泡文本查找（v0.5.2）：先精确匹配主字典；失败后对气泡带参模板做正则骨架匹配。
    /// 骨架 {0}/{1} 位置匹配任意内容（解决玩家名=农场名时无法反推占位符的歧义，
    /// 与信纸模板 GetLetterText 同机制），命中后中文侧由 ApplyPlaceholders 按语义替换。
    /// </summary>
    public string? GetBubbleText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        if (_translations.TryGetValue(text, out var zh))
            return zh;
        foreach (var kv in _bubbleParamEntries)
        {
            if (GetTemplateRegex(kv.Key).IsMatch(text))
                return kv.Value;
        }
        return null;
    }
}
