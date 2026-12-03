using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewValley;
using StardewValley.BellsAndWhistles;
using StardewValley.Menus;

namespace BilingualSubtitle;

public class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        var translationService = new TranslationService(helper, this.Monitor);

        var harmony = new Harmony(this.ModManifest.UniqueID);

        // 对话框：postfix 叠加中文
        DialogueBoxPatches.Initialize(this.Monitor, translationService);
        harmony.Patch(
            original: AccessTools.Method(typeof(DialogueBox), nameof(DialogueBox.draw), new[] { typeof(SpriteBatch) }),
            postfix: new HarmonyMethod(typeof(DialogueBoxPatches), nameof(DialogueBoxPatches.Draw_Postfix))
        );

        // 头顶气泡（v0.5.2，叠加式）：postfix 在英文气泡正上方画中文（alpha/颜色同步渐隐）。
        // 覆盖事件 textAboveHead、商店迎客（SpeechBubbles）、蛋黄酱反应等全部 NPC.showTextAboveHead 入口。
        // 注意：NPC 的 draw 实现是双参 draw(SpriteBatch, float alpha)（NPC.cs:5192）——
        // 单参 draw(SpriteBatch) 在 NPC 无实现（只有基类 Character 的虚声明），patch 虚声明会被 Harmony 拒绝。
        // 祝尼魔（Junimo）气泡为独立入口且不调 base.draw，天然不在此 patch 范围（用户决策：后续再说）。
        NPCPatches.Initialize(this.Monitor, translationService);
        harmony.Patch(
            original: AccessTools.Method(typeof(NPC), nameof(NPC.draw), new[] { typeof(SpriteBatch), typeof(float) }),
            postfix: new HarmonyMethod(typeof(NPCPatches), nameof(NPCPatches.Draw_Postfix))
        );

        // 信件：构造 postfix（存英文副本+算中文分页）、draw prefix（中文模式切字体）+
        //       draw finalizer（恢复字体+画按钮）、receiveLeftClick / receiveKeyPress prefix
        //       （拦截切换按钮与 Z 键）
        LetterPatches.Initialize(this.Monitor, translationService);
        harmony.Patch(
            original: AccessTools.Constructor(typeof(LetterViewerMenu), new[] { typeof(string), typeof(string), typeof(bool) }),
            postfix: new HarmonyMethod(typeof(LetterPatches), nameof(LetterPatches.Ctor_Postfix))
        );
        // 单参构造（string）：事件弹出的信纸（爷爷备忘/大师之书/大赛告示/失落之书页），无 mailTitle，
        // 走文本查找翻译。注意它不链式调用 3 参构造，必须单独 patch。
        harmony.Patch(
            original: AccessTools.Constructor(typeof(LetterViewerMenu), new[] { typeof(string) }),
            postfix: new HarmonyMethod(typeof(LetterPatches), nameof(LetterPatches.CtorText_Postfix))
        );
        // int 构造（int）：秘密笔记（O79）/海岛日记残页（O842）的阅读窗口；
        // Collections 菜单的秘密笔记页签回看也走同一构造。按笔记编号精确查翻译。
        harmony.Patch(
            original: AccessTools.Constructor(typeof(LetterViewerMenu), new[] { typeof(int) }),
            postfix: new HarmonyMethod(typeof(LetterPatches), nameof(LetterPatches.CtorInt_Postfix))
        );
        harmony.Patch(
            original: AccessTools.Method(typeof(LetterViewerMenu), nameof(LetterViewerMenu.draw), new[] { typeof(SpriteBatch) }),
            prefix: new HarmonyMethod(typeof(LetterPatches), nameof(LetterPatches.Draw_Prefix)),
            finalizer: new HarmonyMethod(typeof(LetterPatches), nameof(LetterPatches.Draw_Finalizer))
        );
        // 切换按钮画在光标之前（patch 基类 drawMouse，类型过滤限信件菜单），
        // 保证光标不被按钮盖住（Deferred 排序按调用顺序，原版按钮都在光标前）
        harmony.Patch(
            original: AccessTools.Method(typeof(IClickableMenu), nameof(IClickableMenu.drawMouse)),
            prefix: new HarmonyMethod(typeof(LetterPatches), nameof(LetterPatches.DrawMouse_Prefix))
        );
        harmony.Patch(
            original: AccessTools.Method(typeof(LetterViewerMenu), nameof(LetterViewerMenu.receiveLeftClick), new[] { typeof(int), typeof(int), typeof(bool) }),
            prefix: new HarmonyMethod(typeof(LetterPatches), nameof(LetterPatches.LeftClick_Prefix))
        );
        harmony.Patch(
            original: AccessTools.Method(typeof(LetterViewerMenu), nameof(LetterViewerMenu.receiveKeyPress), new[] { typeof(Keys) }),
            prefix: new HarmonyMethod(typeof(LetterPatches), nameof(LetterPatches.KeyPress_Prefix))
        );

#if DEBUG
        // ===== 测试辅助命令（仅 Debug 构建注册；发布用 Release 构建，命令天然不存在）=====
        // 游戏内聊天框的 /debug 会被 SMAPI 拦截（回复 "nice try"），SMAPI 控制台的 debug
        // 转发也不可用，故自注册命令，走 SMAPI 黑窗口输入。
        // console 命令在后台线程执行：把动作入队，借 UpdateTicked 在游戏主线程执行。
        this.Helper.Events.GameLoop.UpdateTicked += (_, _) =>
        {
            while (_mainThreadQueue.TryDequeue(out var action))
                action();
        };
        this.Helper.ConsoleCommands.Add(
            "showmail",
            "直接打开指定信件：showmail <mailId>（id 用 mails 命令查）。注意会触发信件的 %item 副作用",
            this.OnShowMailCommand);
        this.Helper.ConsoleCommands.Add(
            "mails",
            "列出全部信件 mailId，可带关键词过滤：mails [filter]",
            this.OnMailsCommand);
        this.Helper.ConsoleCommands.Add(
            "say",
            "测试对话框文本路径：say <文本>（含 '#' 会按游戏规则拆分）。以 Strings\\ 开头则先按 key 解析",
            this.OnSayCommand);
        this.Helper.ConsoleCommands.Add(
            "showletter",
            "测试单参信纸路径：showletter <Strings key>（{0}→玩家名, {1}→农场名, 换行→^）",
            this.OnShowLetterCommand);
        this.Helper.ConsoleCommands.Add(
            "startevent",
            "强制开始事件（跳过前置条件和已看检查）：startevent <eventId> [地点名]。地点缺省为当前地点",
            this.OnStartEventCommand);
        this.Helper.ConsoleCommands.Add(
            "shownote",
            "测试秘密笔记：shownote <编号>（1-27 笔记 / 1001-1011 日记残页）。菜单构造不标记已读，无存档副作用",
            this.OnShowNoteCommand);
        this.Helper.ConsoleCommands.Add(
            "notes",
            "列出全部秘密笔记编号（标注图片条目）",
            this.OnNotesCommand);
        this.Helper.ConsoleCommands.Add(
            "seenote",
            "测试辅助：把秘密笔记标记为已读（seenote <编号>），Collections 会出现秘密笔记页签。有存档副作用，可配 unseenote 还原",
            this.OnSeeNoteCommand);
        this.Helper.ConsoleCommands.Add(
            "unseenote",
            "测试辅助：取消秘密笔记已读标记（unseenote <编号>）。全部撤销后页签消失，存档还原",
            this.OnUnSeeNoteCommand);
        this.Helper.ConsoleCommands.Add(
            "magnifier",
            "测试辅助：设置/取消放大镜标记（magnifier on|off）。hasMagnifyingGlass 是 Collections 秘密笔记格子的显示条件（CollectionsPage.cs:393）。有存档副作用",
            this.OnMagnifierCommand);
        this.Helper.ConsoleCommands.Add(
            "giveitem",
            "测试辅助：获得物品（giveitem <物品ID> [数量]）。蛋黄酱=306（对 NPC 使用可测气泡反应）",
            this.OnGiveItemCommand);
        this.Helper.ConsoleCommands.Add(
            "settime",
            "测试辅助：设置当前时间（settime <HHMM>）。例：settime 800（8:00）、settime 1400（14:00）、settime 2200（22:00）。范围 600-2600。NPC 日程按时间分段，建议设置后重新进入当前地图刷新 NPC 位置",
            this.OnSetTimeCommand);
#endif

        this.Monitor.Log("BilingualSubtitle loaded. DialogueBox.draw + LetterViewerMenu patched.", LogLevel.Info);
    }

#if DEBUG
    // console 线程 → 主线程 的动作队列（UpdateTicked 消费）
    private static readonly Queue<Action> _mainThreadQueue = new();

    private void OnShowMailCommand(string command, string[] args)
    {
        if (args.Length == 0)
        {
            this.Monitor.Log("用法：showmail <mailId> [重复次数1-5]。重复次数>1 时拼接正文制造多页长信（测翻页用）", LogLevel.Warn);
            return;
        }
        string mailId = args[0];
        int repeat = 1;
        if (args.Length > 1 && (!int.TryParse(args[1], out repeat) || repeat < 1))
            repeat = 1;
        repeat = Math.Min(repeat, 5);
        _mainThreadQueue.Enqueue(() =>
        {
            try
            {
                if (Game1.gameMode != 3)
                {
                    this.Monitor.Log("需要先载入存档（进入游戏）后才能打开信件。", LogLevel.Warn);
                    return;
                }
                string mail = DataLoader.Mail(Game1.content).GetValueOrDefault(mailId, "");
                if (string.IsNullOrEmpty(mail))
                {
                    this.Monitor.Log($"未找到 mailId '{mailId}'。用 mails 命令列出有效 id。", LogLevel.Warn);
                    return;
                }

                string text;
                if (repeat == 1)
                {
                    text = mail; // 原样打开（保留标题与 %item 命令，与游戏原生行为一致）
                }
                else
                {
                    // 多页测试：拼接正文。
                    // - 第一份保留 %item/%action（测交互物品），后续份剥掉（否则给 N 份物品/加 N 次任务）
                    // - 去掉 [#] 标题分隔（构造函数 mail.Split("[#]")[0] 会丢弃第一个 [#] 之后的全部内容）
                    string body = mail.Split("[#]")[0];
                    string bodyNoCmd = System.Text.RegularExpressions.Regex.Replace(body, @"%(?:item|action)[\s\S]*?%%", "");
                    text = string.Join("^^",
                        Enumerable.Repeat(body, 1).Concat(Enumerable.Repeat(bodyNoCmd, repeat - 1)));
                }

                var menu = new LetterViewerMenu(text, mailId);
                LetterPatches.DebugRepeatChinese(menu, mailId, repeat);
                Game1.activeClickableMenu = menu;
                this.Monitor.Log(
                    repeat > 1
                        ? $"已打开信件 '{mailId}'（正文重复 {repeat} 次的多页测试信；%item 只生效 1 次）"
                        : $"已打开信件 '{mailId}'（信件的 %item 副作用——给物品/加钱/加任务——会生效）",
                    LogLevel.Info);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"打开信件 '{mailId}' 失败：{ex}", LogLevel.Error);
            }
        });
    }

    private void OnMailsCommand(string command, string[] args)
    {
        string? filter = args.Length > 0 ? args[0] : null;
        var keys = DataLoader.Mail(Game1.content).Keys
            .Where(k => filter == null || k.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(k => k)
            .ToList();
        if (keys.Count == 0)
        {
            this.Monitor.Log($"无匹配 '{filter}' 的 mailId。", LogLevel.Info);
            return;
        }
        this.Monitor.Log($"共 {keys.Count} 个 mailId（{DataLoader.Mail(Game1.content).Count} 个总数）：", LogLevel.Info);
        // 每行 6 个，逗号分隔，避免刷 179 行
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < keys.Count; i++)
        {
            sb.Append(keys[i]);
            sb.Append(i % 6 == 5 || i == keys.Count - 1 ? "\n" : ", ");
        }
        this.Monitor.Log(sb.ToString(), LogLevel.Info);
    }

    private void OnSayCommand(string command, string[] args)
    {
        if (args.Length == 0)
        {
            this.Monitor.Log("用法：say <文本>（多词文本直接输入；以 Strings\\ 开头则先按 key 解析）", LogLevel.Warn);
            return;
        }
        string text = string.Join(" ", args);
        _mainThreadQueue.Enqueue(() =>
        {
            try
            {
                if (Game1.gameMode != 3)
                {
                    this.Monitor.Log("需要先载入存档（进入游戏）后才能打开对话框。", LogLevel.Warn);
                    return;
                }
                if (text.StartsWith("Strings\\", StringComparison.OrdinalIgnoreCase))
                    text = Game1.content.LoadString(text);
                Game1.drawDialogueNoTyping(text);
                this.Monitor.Log("已打开文本路径对话框（characterDialogue == null, dialogues[0] 渲染）", LogLevel.Info);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"打开文本对话框失败：{ex.Message}", LogLevel.Error);
            }
        });
    }

    private void OnShowLetterCommand(string command, string[] args)
    {
        if (args.Length == 0)
        {
            this.Monitor.Log("用法：showletter <Strings key>。例如：showletter Strings\\Locations:Farm_GrandpaNote", LogLevel.Warn);
            return;
        }
        string key = args[0];
        _mainThreadQueue.Enqueue(() =>
        {
            try
            {
                if (Game1.gameMode != 3)
                {
                    this.Monitor.Log("需要先载入存档（进入游戏）后才能打开信纸。", LogLevel.Warn);
                    return;
                }
                // 模拟真实调用点的参数注入：Farm.cs:1126（{0}=玩家名）、GameLocation.cs:10466（{0}名 {1}农场名）
                string text = Game1.content.LoadString(key)
                    .Replace("{0}", Game1.player.Name)
                    .Replace("{1}", Game1.player.farmName.Value)
                    .Replace('\n', '^');
                Game1.drawLetterMessage(text);
                this.Monitor.Log($"已打开信纸 '{key}'（单参构造文本路径，可测 CN/EN 切换）", LogLevel.Info);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"打开信纸失败：{ex.Message}（检查 key 是否有效）", LogLevel.Error);
            }
        });
    }

    private void OnStartEventCommand(string command, string[] args)
    {
        if (args.Length == 0)
        {
            this.Monitor.Log("用法：startevent <eventId> [地点名]。例：startevent 4 Town（阿比盖尔墓地事件）。" +
                "地点缺省为当前地点。注意：事件可能带存档副作用（旗标/物品/评分），请自行把握", LogLevel.Warn);
            return;
        }
        string eventId = args[0];
        string? locationName = args.Length > 1 ? args[1] : null;
        _mainThreadQueue.Enqueue(() =>
        {
            try
            {
                if (Game1.gameMode != 3)
                {
                    this.Monitor.Log("需要先载入存档（进入游戏）后才能开始事件。", LogLevel.Warn);
                    return;
                }
                if (Game1.eventUp || Game1.activeClickableMenu != null)
                {
                    this.Monitor.Log("当前有事件或菜单正在进行，请先退出。", LogLevel.Warn);
                    return;
                }

                // 统一走官方 PlayEvent：同地点（淡出+startEvent）与跨地点（warp+OnLoad）
                // 两条分支都由它处理。手工拼 warp 流程会漏掉同地点分支。
                bool ok;
                if (locationName == null)
                {
                    ok = Game1.PlayEvent(eventId, checkPreconditions: false, checkSeen: false);
                }
                else
                {
                    GameLocation? location = Utility.fuzzyLocationSearch(locationName);
                    if (location == null)
                    {
                        this.Monitor.Log($"找不到地点 '{locationName}'。", LogLevel.Error);
                        return;
                    }
                    ok = Game1.PlayEvent(eventId, location, out _, checkPreconditions: false, checkSeen: false);
                }

                if (ok)
                    this.Monitor.Log($"已开始事件 '{eventId}'（跳过前置条件与已看检查）。", LogLevel.Info);
                else
                    this.Monitor.Log($"事件 '{eventId}' 未开始：当前/指定地点没有此事件 id。" +
                        $"可先走到对应地点再执行 startevent {eventId}（不带地点名走当前地点分支）。", LogLevel.Warn);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"开始事件 '{eventId}' 失败：{ex.Message}", LogLevel.Error);
            }
        });
    }

    private void OnShowNoteCommand(string command, string[] args)
    {
        if (args.Length == 0 || !int.TryParse(args[0], out int index))
        {
            this.Monitor.Log("用法：shownote <编号>。1-27（秘密笔记）/ 1001-1011（海岛日记残页）。" +
                "图片条目（如 11）也可打开，用于测试无文本时不出现切换按钮", LogLevel.Warn);
            return;
        }
        _mainThreadQueue.Enqueue(() =>
        {
            try
            {
                if (Game1.gameMode != 3)
                {
                    this.Monitor.Log("需要先载入存档（进入游戏）后才能打开秘密笔记。", LogLevel.Warn);
                    return;
                }
                // 直接构造菜单：不标记已读（secretNotesSeen 在 Object.use 里）、不触发任务副作用，
                // 可反复开关。revealGiftTaste（笔记 1-9 的礼物提示解锁）会触发但幂等无害。
                var menu = new LetterViewerMenu(index);
                Game1.activeClickableMenu = menu;
                bool isImage = DataLoader.SecretNotes(Game1.content)[index].StartsWith("!");
                this.Monitor.Log(isImage
                    ? $"已打开秘密笔记 #{index}（图片条目：无文本，不应出现 CN/EN 切换按钮）"
                    : $"已打开秘密笔记 #{index}（文本条目：可测 CN/EN 切换按钮与 Z 键）", LogLevel.Info);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"打开秘密笔记 '{args.FirstOrDefault()}' 失败：{ex.Message}" +
                    "（检查编号是否有效：用 notes 命令列出）", LogLevel.Error);
            }
        });
    }

    private void OnNotesCommand(string command, string[] args)
    {
        _mainThreadQueue.Enqueue(() =>
        {
            if (Game1.gameMode != 3)
            {
                this.Monitor.Log("需要先载入存档（进入游戏）后才能读取秘密笔记数据。", LogLevel.Warn);
                return;
            }
            var data = DataLoader.SecretNotes(Game1.content);
            var keys = data.Keys.OrderBy(n => n).ToList();
            int images = data.Values.Count(v => v.StartsWith("!"));
            this.Monitor.Log($"秘密笔记数据共 {data.Count} 条（图片 {images} / 文本 {data.Count - images}）：", LogLevel.Info);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < keys.Count; i++)
            {
                bool img = data[keys[i]].StartsWith("!");
                sb.Append(keys[i] + (img ? "(图)" : "") + (i % 8 == 7 || i == keys.Count - 1 ? "\n" : ", "));
            }
            this.Monitor.Log(sb.ToString(), LogLevel.Info);
        });
    }

    private void OnSeeNoteCommand(string command, string[] args)
    {
        if (args.Length == 0 || !int.TryParse(args[0], out int index))
        {
            this.Monitor.Log("用法：seenote <编号>。有效编号用 notes 命令查。作用：标记已读 → Collections 出现「秘密笔记」页签（回看测试用）", LogLevel.Warn);
            return;
        }
        _mainThreadQueue.Enqueue(() =>
        {
            if (Game1.gameMode != 3)
            {
                this.Monitor.Log("需要先载入存档（进入游戏）后才能修改。", LogLevel.Warn);
                return;
            }
            if (!DataLoader.SecretNotes(Game1.content).ContainsKey(index))
            {
                this.Monitor.Log($"编号 {index} 不在秘密笔记数据中。用 notes 命令列出有效编号。", LogLevel.Warn);
                return;
            }
            if (!Game1.player.secretNotesSeen.Add(index))
            {
                this.Monitor.Log($"笔记 #{index} 已是已读状态，无需重复标记。", LogLevel.Info);
                return;
            }
            this.Monitor.Log($"已把笔记 #{index} 标记为已读（存档副作用）。打开游戏菜单 → Collections → 左侧「秘密笔记」页签可回看测试。" +
                $"测完执行 unseenote {index} 还原该条标记。", LogLevel.Info);
        });
    }

    private void OnUnSeeNoteCommand(string command, string[] args)
    {
        if (args.Length == 0 || !int.TryParse(args[0], out int index))
        {
            this.Monitor.Log("用法：unseenote <编号>。撤销 seenote 的已读标记（还原存档）", LogLevel.Warn);
            return;
        }
        _mainThreadQueue.Enqueue(() =>
        {
            if (Game1.gameMode != 3)
            {
                this.Monitor.Log("需要先载入存档（进入游戏）后才能修改。", LogLevel.Warn);
                return;
            }
            if (Game1.player.secretNotesSeen.Remove(index))
            {
                this.Monitor.Log($"已撤销笔记 #{index} 的已读标记。若全部撤销（secretNotesSeen 清空），Collections 的页签会消失，存档还原。", LogLevel.Info);
            }
            else
            {
                this.Monitor.Log($"笔记 #{index} 本来就不是已读状态。", LogLevel.Info);
            }
        });
    }

    private void OnMagnifierCommand(string command, string[] args)
    {
        string mode = args.FirstOrDefault()?.ToLowerInvariant() ?? "";
        if (mode != "on" && mode != "off")
        {
            this.Monitor.Log("用法：magnifier on|off。on=标记持有放大镜（Collections 秘密笔记格子显示条件）；off=还原", LogLevel.Warn);
            return;
        }
        bool value = mode == "on";
        _mainThreadQueue.Enqueue(() =>
        {
            if (Game1.gameMode != 3)
            {
                this.Monitor.Log("需要先载入存档（进入游戏）后才能修改。", LogLevel.Warn);
                return;
            }
            // hasMagnifyingGlass 是计算属性：底层存储在 mailReceived 的 "HasMagnifyingGlass" 标记
            // （setter 走 Toggle，off 时移除，存档完全还原）
            Game1.player.hasMagnifyingGlass = value;
            this.Monitor.Log(value
                ? "hasMagnifyingGlass = true（存档副作用）。Collections 的秘密笔记区现在会显示格子（已读的笔记可点开回看）。测完执行 magnifier off 还原。"
                : "hasMagnifyingGlass = false（还原）。",
                LogLevel.Info);
        });
    }

    private void OnGiveItemCommand(string command, string[] args)
    {
        if (args.Length == 0 || !int.TryParse(args[0], out int itemId))
        {
            this.Monitor.Log("用法：giveitem <物品ID> [数量]。示例：giveitem 306（蛋黄酱）、giveitem 72 5（钻石×5）", LogLevel.Warn);
            return;
        }
        int count = args.Length > 1 && int.TryParse(args[1], out int c) ? Math.Max(1, Math.Min(999, c)) : 1;
        _mainThreadQueue.Enqueue(() =>
        {
            try
            {
                if (Game1.gameMode != 3)
                {
                    this.Monitor.Log("需要先载入存档（进入游戏）后才能给物品。", LogLevel.Warn);
                    return;
                }
                var item = new StardewValley.Object(itemId.ToString(), count);
                Game1.player.addItemToInventory(item);
                this.Monitor.Log($"已获得 {count} × {item.DisplayName}（物品ID {itemId}）。", LogLevel.Info);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"给物品失败（物品ID {itemId}）：{ex.Message}。检查物品ID是否有效（蛋黄酱=306）。", LogLevel.Error);
            }
        });
    }

    private void OnSetTimeCommand(string command, string[] args)
    {
        // Game1.timeOfDay 是「HHMM 数字制」：800 = 8:00，1330 = 13:30，600 = 6:00，2600 = 凌晨 2:00。
        // 限定 3-4 位数字避免 "8"（0:08）这类歧义输入。
        if (args.Length == 0 || args[0].Length < 3 || args[0].Length > 4 || !int.TryParse(args[0], out int hhmm))
        {
            this.Monitor.Log("用法：settime <HHMM>（3-4 位数字）。示例：settime 800（8:00）、settime 1400（14:00）、settime 2200（22:00）、settime 2600（凌晨2:00）", LogLevel.Warn);
            return;
        }
        if (hhmm < 600 || hhmm > 2600)
        {
            this.Monitor.Log("时间需在 600（6:00）到 2600（凌晨2:00）之间。", LogLevel.Warn);
            return;
        }
        _mainThreadQueue.Enqueue(() =>
        {
            Game1.timeOfDay = hhmm;
            this.Monitor.Log($"已设置时间：{hhmm / 100}:{hhmm % 100:D2}。", LogLevel.Info);
            this.Monitor.Log("提示：日程只能向前推进（时间回退不会让 NPC 走回头路）；NPC 位置在重新进入当前地图后按新时间刷新。", LogLevel.Info);
        });
    }
#endif
}

internal static class DialogueBoxPatches
{
    private static IMonitor _monitor = null!;
    private static TranslationService? _translations;

    // draw 每帧调用(60fps)，用缓存避免重复处理：
    //   _lastDialogue      — 上一帧的对话文本，控制查翻译/log 只在内容变化时做
    //   _currentTranslation — 当前对话的中文译文，每帧绘制时复用
    private static string _lastDialogue = "";
    private static string? _currentTranslation = null;

    // v0.5.0 问答框 hover 选项的译文缓存（按框实例挂载，框销毁自动回收）。
    // 鼠标/键盘停留在同一行时每帧复用；行切换时重查。无译文缓存 null（回退显示问题译文）。
    private sealed class ResponseHoverState
    {
        public int Index = -1;
        public string? Zh;
    }

    private static readonly ConditionalWeakTable<DialogueBox, ResponseHoverState> _hoverStates = new();

    internal static void Initialize(IMonitor monitor, TranslationService translations)
    {
        _monitor = monitor;
        _translations = translations;
    }

    internal static void Draw_Postfix(DialogueBox __instance, SpriteBatch b)
    {
        try
        {
            // 过渡动画期间不处理：draw 方法在 transitioning 时走简化分支并 return，
            // 此时 getCurrentString() 可能返回 #$e# 后的内容（不属于当前对话句），
            // 会导致关闭过渡时"闪一下"显示不该出现的内容。对比测试确认原版无此现象。
            if (__instance.transitioning)
                return;

            // getCurrentString() 统一覆盖两条路径：
            //   characterDialogue != null → NPC 对话（日常对话 / 事件 speak）
            //   characterDialogue == null 且 dialogues 非空 → 文本路径
            //     （事件 message 旁白 / drawObjectDialogue / quickQuestion 问题文本）
            var dialogue = __instance.characterDialogue;
            string current = __instance.getCurrentString() ?? "";

            // v0.5.0 问答框选项译文：hover/键盘选中的选项行 → 框底下方显示该行译文（问题译文隐藏）。
            // selectedResponse 由原版 performHoverAction 统一维护（鼠标 hover、手柄 snap 都写入它），
            // 键盘上下选择同样走该字段——三种输入一个 public 字段全覆盖，无需自行复现行区间公式。
            // 问题打字机未完时选项尚未出现，selectedResponse 不会命中（原版 performHoverAction 有同样前置检查）。
            // 无译文（数据缺失）时 TryDraw 返回 false → 回退画问题译文，不闪空。
            // 注意：必须在 IsNullOrEmpty(current) 早退之前——"无问题、纯选项"型 quickQuestion
            // （如 Backwoods#6963327，命令里问题为空串）的 dialogues[0] = ""，
            // 若先早退，此类框的选项译文管线整段失效。空文本时 charIdx(0) >= -1 恒成立，天然兼容。
            if (__instance.isQuestion
                && __instance.responses.Length > 0
                && __instance.characterIndexInDialogue >= current.Length - 1
                && __instance.selectedResponse >= 0
                && __instance.selectedResponse < __instance.responses.Length
                && TryDrawResponseTranslation(__instance, __instance.selectedResponse, b))
            {
                return;
            }

            // 无问题文本（纯选项型 quickQuestion）：无 hover 时没有可显示的内容
            if (string.IsNullOrEmpty(current))
                return;

            // 对话内容变化时：查翻译 + 占位符正向替换 + log（每句话只做一次，非每帧）
            if (current != _lastDialogue)
            {
                _lastDialogue = current;
                _currentTranslation = _translations?.Get(current);
                if (_currentTranslation != null)
                {
                    // 中文数据保留 @ %farm 等占位符（与游戏构造英文文本一致），显示前替换。
                    // 不替换的话 SpriteText 会画出 @ 的字形（一个特殊图标）而非玩家名。
                    _currentTranslation = _translations.ApplyPlaceholders(_currentTranslation);
                }
                string speaker = dialogue?.speaker?.displayName ?? "(旁白)";
                string tag = _currentTranslation != null ? $" → {_currentTranslation}" : " (无翻译)";
                _monitor.Log($"[hook] {speaker}: {current}{tag}", LogLevel.Debug);
            }

            // 每帧：有翻译就画中文（画面每帧重绘，必须每帧画）
            if (_currentTranslation == null)
                return;

            if (!FontCache.IsLoaded)
                FontCache.Load();

            // 在对话框下方画中文，留出边框/阴影距离
            // 问答框（quickQuestion）：选项画在框内（heightForQuestions 向上扩展），
            // 中文叠加在框底之下，不会与选项按钮重叠。
            int chineseX = __instance.x + 8;
            int chineseY = __instance.y + __instance.height + 12;
            int chineseWidth = __instance.width - 16;

            var snap = FontCache.SaveAndApply();
            try
            {
                // 算中文高度，画半透明背景条提高可读性
                int chineseHeight = SpriteText.getHeightOfString(_currentTranslation, chineseWidth);
                b.Draw(Game1.staminaRect,
                    new Rectangle(chineseX - 6, chineseY - 4, chineseWidth + 12, chineseHeight + 8),
                    Color.Black * 0.55f);
                // 画中文译文（白色，在半透明黑背景上清晰）
                SpriteText.drawString(b, _currentTranslation, chineseX, chineseY,
                    width: chineseWidth, color: Color.White);
            }
            finally
            {
                FontCache.Restore(snap);
            }
        }
        catch (Exception ex)
        {
            _monitor.Log($"Failed in {nameof(Draw_Postfix)}:\n{ex}", LogLevel.Error);
        }
    }

    /// <summary>
    /// v0.5.0 画 hover 选项行的中文译文（框底下方，与问题译文同位置同样式：黑底 + 白字）。
    /// 交互设计（2026-12-02 定稿）：同一块框底空间内容互斥——无 hover 显示问题译文，
    /// hover 哪个选项就只显示哪个选项的译文，解决多行译文叠加出屏问题。
    /// 查询 + ApplyPlaceholders 结果按 (框实例, 行号) 缓存；无译文返回 false（调用方回退画问题译文）。
    /// </summary>
    private static bool TryDrawResponseTranslation(DialogueBox box, int index, SpriteBatch b)
    {
        try
        {
            string en = box.responses[index].responseText;
            if (string.IsNullOrEmpty(en))
                return false;

            var state = _hoverStates.GetOrCreateValue(box);
            if (state.Index != index)
            {
                state.Index = index;
                string? zh = _translations?.Get(en);
                if (zh != null && _translations != null)
                    zh = _translations.ApplyPlaceholders(zh);
                state.Zh = string.IsNullOrEmpty(zh) ? null : zh;
                _monitor.Log($"[hook] 选项 {index + 1}/{box.responses.Length}: {en} → {state.Zh ?? "(无翻译)"}", LogLevel.Debug);
            }
            if (state.Zh == null)
                return false;

            if (!FontCache.IsLoaded)
                FontCache.Load();

            int chineseX = box.x + 8;
            int chineseY = box.y + box.height + 12;
            int chineseWidth = box.width - 16;

            var snap = FontCache.SaveAndApply();
            try
            {
                int chineseHeight = SpriteText.getHeightOfString(state.Zh, chineseWidth);
                b.Draw(Game1.staminaRect,
                    new Rectangle(chineseX - 6, chineseY - 4, chineseWidth + 12, chineseHeight + 8),
                    Color.Black * 0.55f);
                SpriteText.drawString(b, state.Zh, chineseX, chineseY, width: chineseWidth, color: Color.White);
            }
            finally
            {
                FontCache.Restore(snap);
            }
            return true;
        }
        catch (Exception ex)
        {
            _monitor.Log($"Failed in {nameof(TryDrawResponseTranslation)}:\n{ex}", LogLevel.Error);
            return false;
        }
    }
}
