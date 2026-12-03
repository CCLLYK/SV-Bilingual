#!/usr/bin/env python3
"""
从星露谷游戏数据中提取英中对照翻译（面向《Bilingual Subtitle》Mod 的数据模板版）。

这是模板版脚本：路径为占位符，填入你自己的目录即可运行。
逻辑与作者自用版完全一致，自用版更新时本文件会同步。

原理：
  游戏的文本数据按语言分文件存储，如 Evelyn.json（英文）和 Evelyn.zh-CN.json（中文），
  两边 key 相同、结构对齐。本脚本逐源解析、中英配对，生成 { "英文原文": "中文译文" } 对照表。

  1. Characters/Dialogue/*.json → dialogues.json      NPC 日常对话（叠加管线）
  2. Data/mail.json             → mails.json          信件（整信替换管线，按 mailTitle 索引）
  3. Strings/*.json             → strings.json        字符串表（对话式标记体系）
                                   letter_strings.json 信纸文本（失落之书/地图告示/精选信纸）
  4. Data/Events/*.json         → events.json         事件脚本文本（speak/message/头顶台词/问答）
  5. Data/SecretNotes.json      → secret_notes.json   秘密笔记/日记残页（按编号索引）

  对话文本按 #$b# / #$e# 拆分多句，去掉命令标记（$h $s 等）与 ${a^b}$ 性别块（展开为男/女两条）。
  事件脚本按引号感知规则切命令（镜像 Event.ParseCommands / ArgUtility.SplitQuoteAware）。

标记符号的完整对照（含源码出处）见 Mod 仓库的 Docs/翻译数据说明.md。

前置条件：
  需要先用 StardewXnbHack 把游戏 Content 解包成 json 格式（得到 Characters/Data/Strings 等子目录）。

用法：
  1. 修改下方两个占位路径（标注 ← 改这里）
  2. python extract_translations_template.py
  3. 生成的 6 份 json 复制到 Mod 的 translations/ 目录即可被 Mod 加载
"""

import json
import os
import re
import sys

# ===== 配置 =====

# 游戏解包目录：StardewXnbHack 解包产物，含 Characters / Data / Strings 等子目录
# Windows 示例：r"D:\Games\Stardew Valley\Content (unpacked)"
# macOS / Linux 示例：r"/path/to/Stardew Valley/Content (unpacked)"
UNPACKED_DIR = r"your_path"                                           # ← 改这里

# 输出目录：Mod 的 translations 文件夹（5 份 json 输出到这里），不存在会自动创建
# Windows 示例：r"D:\Mods\BilingualSubtitle\translations"
# macOS / Linux 示例：r"/path/to/BilingualSubtitle/translations"
TRANSLATIONS_DIR = r"your_path"                                       # ← 改这里

# ---- 以下路径由上面两项自动派生，一般无需修改 ----
DIALOGUE_DIR = os.path.join(UNPACKED_DIR, 'Characters', 'Dialogue')
DIALOGUE_OUTPUT_FILE = os.path.join(TRANSLATIONS_DIR, 'dialogues.json')

MAIL_DIR = os.path.join(UNPACKED_DIR, 'Data')
MAIL_OUTPUT_FILE = os.path.join(TRANSLATIONS_DIR, 'mails.json')

STRINGS_DIR = os.path.join(UNPACKED_DIR, 'Strings')
STRINGS_OUTPUT_FILE = os.path.join(TRANSLATIONS_DIR, 'strings.json')
BUBBLE_OUTPUT_FILE = os.path.join(TRANSLATIONS_DIR, 'bubble_templates.json')
LETTER_OUTPUT_FILE = os.path.join(TRANSLATIONS_DIR, 'letter_strings.json')

EVENTS_DIR = os.path.join(UNPACKED_DIR, 'Data', 'Events')
EVENTS_OUTPUT_FILE = os.path.join(TRANSLATIONS_DIR, 'events.json')

# 手工对齐补丁：官方中英本地化结构不一致的事件（提取器安全策略会整事件跳过）。
# key = "地点文件名#事件key前缀"；value = [(英文原文, 中文译文), ...]
# ——人工核对过的语义位置对齐文本对，走 extract_pairs 正常清理管线入库。
# 已知案例：Backwoods#6963327（阿比盖尔杀怪，14 心事件）官方中文删了第 4 个选项及对应反应分支
# （11 种语言中 10 种都有 4 选项，唯简中删——2026-12-02 实证）。
# 注意：游戏更新后这些条目需人工复核。
# 自创翻译声明：下方标记【自创】的两条无官方译文可用（官方中文删除的内容），
# 为 2026-12-02 经用户批准的人工补译（参考日/德/韩版本语气），与官方提取数据区分。
EVENT_ALIGNMENT_OVERRIDES = {
    "Backwoods#6963327": [
        ("*gasp*...!$7", "嘶呼……！$7"),
        ("@...?$6", "@……？$6"),
        ("@... are you okay?$6", "@……你没事吧？$6"),
        ("It looks like you're just scraped up a little... you had me worried!",
         "看起来只是有一些擦伤……你可让我担心坏了！"),
        ("I... I've never taken a life before...$s", "我……我之前从来没有杀过活物……$s"),
        ("It's sad, but there was no other option.", "这令人难过，但我们没有其他选择。"),
        ("Monsters don't deserve our sympathy!", "怪物不值得我们同情！"),
        ("It's a harsh world, kid.", "孩子，这个世界很残酷。"),
        ("Yeah... I did what I had to do.$s#$b#I guess the world's a pretty tough place. It was either you or him, right?$6",
         "是啊……我做了该做的事。$s#$b#我想世界是非常残酷的。不论是对你来说，还是对他来说……$6"),
        ("...Aren't they just trying to survive, like us?$s#$b#They may be our enemies, but I still think they deserve sympathy.$6#$b#Still... I did what had to be done.$6",
         "……他们难道不是跟我们一样，只是想生存下去吗？$s#$b#他们可能是我们的敌人，但我仍然认为他们值得同情。$6#$b#不过……我还是做了该做的事。$6"),
        ("Huh? That's pretty funny coming from someone who just got rescued...$h#$b#But... yeah... Sometimes reality forces us to do things we'd rather not... Guess I'm learning that the hard way.$6",
         "是啊……我开始明白了……$h#$b#有时候现实迫使我们做一些我们不愿做的事情……这还挺难接受的。$6"),
        ("Look... You've gotta be more careful from now on. I don't want to lose you.",
         "从现在起，你必须更加小心。我不想失去你。"),
        ("Let's put him to rest nearby... okay?$6", "我们找个安静的地方把它埋掉吧……$6"),
        # 【自创】官方中文删除的第 4 选项（参考日「殺す必要があったの？」德「Musstest du ihn töten?」语气）
        ("Did you have to kill him?", "你非得杀了它不可吗？"),
        # 【自创】官方中文删除的第 4 反应分支（"guilt trip" 内疚绑架，取直白译法）
        ("Hey! I saved your life, didn't I? Maybe you should think about that instead of putting me on a guilt trip.$a",
         "嘿！是我救了你一命，没错吧？你该好好想想这一点，而不是让我内疚。$a"),
    ],
}

# 自创翻译值覆盖：对已提取条目强制替换中文值（用于官方中文「照抄英文/漏翻」的条目）。
# key = 英文原文（提取产物中的 key）；value = 自创中文。只覆盖已存在的 key，不新增。
# 与 EVENT_ALIGNMENT_OVERRIDES 的区别：那是对齐「结构不一致」的事件；本表替换「结构一致但官方未翻」的值。
# 注意：覆盖发生在清理管线之后（直接替换最终值），游戏更新后需人工复核。
TRANSLATION_VALUE_OVERRIDES = {
    # 【自创】祝尼魔 bundle 祝贺语（官方中文照抄英文，2026-12-02 用户批准补译）
    "We    the  Junimo are    happy to    aid  you.  In     return we     ask for gifts   of      the valley.    If you   are one     with    forest   magic    then you    will   see    the true    nature   of  this scroll.":
        "我们祝尼魔很乐意帮助你。作为回报，我们请求山谷的馈赠。若你与森林魔法心意相通，便能看见这卷轴真正的模样。",
}

# 秘密笔记/日记残页：Data/SecretNotes.json(英) 与 .zh-CN.json(中)，按编号 key 对齐
# key 为笔记编号："1"-"27" 秘密笔记（O79）、"1001"-"1011" 海岛日记残页（O842，>= JOURNAL_INDEX 1000）
SECRET_NOTES_DIR = os.path.join(UNPACKED_DIR, 'Data')
SECRET_NOTES_OUTPUT_FILE = os.path.join(TRANSLATIONS_DIR, 'secret_notes.json')

# strings 表分两种标记体系：
# - 对话式（流经 Dialogue/头顶气泡显示，和 Characters/Dialogue 同一套标记体系）：
#     StringsFromCSFiles、Characters、SpeechBubbles（v0.5.2 纳入：NPC 进店迎客等头顶气泡，
#     70 条官方中文完整）。SpeechBubbles 的带参条目（{0}=玩家名 {1}=农场名，LoadString 注入）
#     单独输出 bubble_templates.json 供运行时正则骨架匹配（玩家名=农场名时精确匹配必然失败）
# - 信纸式（流经 LetterViewerMenu 显示）：Notes（失落之书页）、StringsFromMaps（地图告示）
STRINGS_TABLES_DIALOGUE_STYLE = ["StringsFromCSFiles", "Characters", "SpeechBubbles"]
STRINGS_TABLES_LETTER_STYLE = ["Notes", "StringsFromMaps"]
# 排除的信纸 key：{0} 语义不是玩家名（如 CranePlay 的价格），不参与 Mod 端带参模板正则匹配，
# 避免骨架误命中后把价格替换成玩家名。它们也不在双语字幕目标内，整体不提取。
STRINGS_LETTER_EXCLUDE_KEYS = {"MovieTheater_CranePlay"}

# 精选信纸 key：单参 LetterViewerMenu(string) 构造的文本来源（爷爷备忘/大师之书/大赛告示），
# 位于 Locations / 1_6_Strings 表（这两张表其余条目不经信纸/对话框显示，不整体并入）
CURATED_LETTER_TABLES = {
    "Locations": ["Farm_GrandpaNote"],
    "1_6_Strings": ["GrandpaMasteryNote", "FishingDerbySign", "SquidFestSign"],
}
# 注意：带 {0}/{1} 参数的模板 key 保留原形入库（不映射成 @/%farm）——
# 运行时靠正则骨架匹配（占位符位置匹配任意内容），玩家名/农场名由 Mod 按语义替换。
# 保留原形的原因：玩家名=农场名=同一字符串（如都是 "1"）时，显示文本无法反推占位符语义。

OUTPUT_FILE = DIALOGUE_OUTPUT_FILE  # 旧名兼容

# ===== 正则 =====

# 对话分隔符：#$b#（对话分隔）和 #$e#（对话结束+继续）
# 用非捕获组 (?:b|e) 避免 re.split 把 b/e 放进结果
SPLIT_RE = re.compile(r'#\$(?:b|e)#')

# 清理标记（按顺序执行）：
# 1. #$...# 形式：#$1 key#（引用）、#$r ...#（响应）等
HASH_CMD_RE = re.compile(r'#\$\w+(?:\s+[^\s#]+)*#')
# 2. $xxx 形式：$h（happy）、$s（sad）、$u（unique）、$k（kill）、$9 等（含数字标记）
DOLLAR_CMD_RE = re.compile(r'\$[a-zA-Z0-9]+')
# 3. %xxx 命令标记（%noturn 等），但保留已知占位符（游戏运行时替换成实际值）
#    占位符：%spouse %farm %time %kid1 %kid2 %firstnameletter %favorite
PERCENT_CMD_RE = re.compile(r'%(?!spouse|farm|time|kid1|kid2|firstnameletter|favorite)[a-zA-Z0-9]+')

# 语言后缀（跳过非英文文件）
LANG_SUFFIX_RE = re.compile(
    r'\.(zh-CN|de-DE|es-ES|fr-FR|hu-HU|it-IT|ja-JP|ko-KR|pt-BR|ru-RU|tr-TR)\.json$'
)

# 性别 token 块：${Mr.^Ms.}$（Dialogue.applyGenderSwitchBlocks，Dialogue.cs:1094）
# 运行时按玩家性别解析成对应称呼；提取时展开为男/女两条候选文本都入库。
# 块内允许 {0} 这类 LoadString 模板占位符（如 ItemDeliveryQuest 的送货文本）。
# 注意裸 ^ 的性别切换（前半男版后半女版）由 _extract_single 的 ^ 拆分处理，两者是不同语法。
GENDER_TOKEN_RE = re.compile(r'\$\{((?:[^{}]|\{\d+\})*)\}\$')


def _gender_variant(token_content, male):
    """token 块内容取男版或女版段（游戏按 '¦' 或 '^' 分割，取首/尾段）。"""
    parts = token_content.split('¦') if '¦' in token_content else token_content.split('^')
    return parts[0] if male else parts[-1]


def expand_gender_tokens(text):
    """含 ${a^b}$ 块的文本展开为 [男版, 女版]；无块返回 [原文本]。"""
    if '${' not in text:
        return [text]
    return [
        GENDER_TOKEN_RE.sub(lambda m: _gender_variant(m.group(1), True), text),
        GENDER_TOKEN_RE.sub(lambda m: _gender_variant(m.group(1), False), text),
    ]


def clean_text(text):
    """去掉对话命令标记，返回纯文本。模拟 getCurrentString() 的处理。"""
    text = HASH_CMD_RE.sub('', text)
    text = DOLLAR_CMD_RE.sub('', text)
    text = PERCENT_CMD_RE.sub('', text)
    return text.strip()


# ===== 信件清理 =====
# 信件文本（mail.json）与对话（Dialogue）标记体系不同：
#   - ^ 在信件里是换行符（Dialogue 里是性别切换），必须保留
#   - @ 是玩家名占位符，保留（运行时由 Mod 替换为 Game1.player.Name）
#   - %item ... %% / %action ... %% 成对命令，整段剥掉（游戏构造信件时已消费）
#   - [#] 后是信件标题，取 [0] 即正文
#   - [letterbg n] / [textcolor x] 等方括号格式标签，剥掉
#   - 独立 %xxx 命令（%noturn 等）剥掉，但保留占位符白名单

MAIL_ITEM_RE = re.compile(r'%item[\s\S]*?%%')
MAIL_ACTION_RE = re.compile(r'%action[\s\S]*?%%')
MAIL_TAG_RE = re.compile(r'\[[a-zA-Z]+[^\]]*\]')
# 信纸式文本里游戏真正消费的标签只有 letterbg / textcolor 两种
# （LetterViewerMenu.ApplyCustomFormatting 只识别这两个，其余 [..] 是正文，不能剥）
LETTER_TAG_RE = re.compile(r'\[(?:letterbg|textcolor)[^\]]*\]')
MAIL_PERCENT_CMD_RE = re.compile(
    r'%(?!spouse|farm|time|kid1|kid2|firstnameletter|favorite|secretsanta|season|year)[a-zA-Z0-9]+'
)
MAIL_DOUBLE_PERCENT_RE = re.compile(r'%%')


def clean_mail_text(text):
    """清理信件中文文本：剥掉命令/格式标记，保留可读正文 + 换行(^) + 占位符(@ %farm 等)。"""
    text = text.split('[#]')[0]        # 取正文（[#] 后是标题）
    text = MAIL_ITEM_RE.sub('', text)   # 剥 %item ... %%
    text = MAIL_ACTION_RE.sub('', text) # 剥 %action ... %%
    text = MAIL_TAG_RE.sub('', text)    # 剥 [letterbg]/[textcolor] 等
    text = MAIL_PERCENT_CMD_RE.sub('', text)  # 剥独立 %cmd，保留占位符
    text = MAIL_DOUBLE_PERCENT_RE.sub('', text)  # 兜底残余 %%
    return text.strip()


# ===== 秘密笔记清理 =====
# 秘密笔记/日记残页（LetterViewerMenu(int) 构造）标记体系（LetterViewerMenu.cs:139-149）：
#   - '!' 开头 → 图片笔记（SecretNotesImages 图集），无文本，提取时跳过
#   - '^' 换行、'@' 玩家名占位符，保留（@ 由 Mod 运行时 ApplyPlaceholders 替换）
#   - %revealtaste:NPC:itemId：运行时（Utility.ParseGiftReveals）只作 revealGiftTaste 副作用
#     （解锁 NPC 礼物喜好提示），随后整段从文本删除——不产生可见内容，提取时同步剥掉。
#     兼容旧格式（标记后直接跟名字+数字，无冒号）。
#   - [letterbg]/[textcolor] 标签被 ApplyCustomFormatting 消费，防御性剥掉（当前数据无）
SECRET_NOTE_REVEALTASTE_RE = re.compile(r'%revealtaste:?[^\s#%${^*]*')
SECRET_NOTE_BARE_REVEALTASTE_RE = re.compile(r'%revealtaste')


def clean_secret_note_text(text):
    """清理秘密笔记中文文本：剥 %revealtaste 标记与格式标签，保留正文 + 换行(^) + @ 占位符。"""
    text = SECRET_NOTE_REVEALTASTE_RE.sub('', text)
    text = SECRET_NOTE_BARE_REVEALTASTE_RE.sub('', text)
    text = LETTER_TAG_RE.sub('', text)
    return text.strip()


def extract_pairs(en_value, zh_value):
    """从一对英文/中文对话 value 提取英中对照。按分隔符拆分多句。"""
    en_multi = en_value.split('||')
    zh_multi = zh_value.split('||')

    pairs = []
    if len(en_multi) == len(zh_multi):
        for en_m, zh_m in zip(en_multi, zh_multi):
            pairs.extend(_extract_single(en_m, zh_m))
    else:
        pairs.extend(_extract_single(en_value, zh_value))
    return pairs


def _extract_single(en_value, zh_value):
    """单个对话（已按 || 拆分后）的提取。先展开 ${a^b}$ 性别 token 块，再做后续拆分清理。
    常见情形：英文侧有性别块（Mr./Ms.），中文侧不区分性别——此时英文男/女两条
    各与同一条中文配对。"""
    en_variants = expand_gender_tokens(en_value)
    zh_variants = expand_gender_tokens(zh_value)
    if len(en_variants) == len(zh_variants):
        pairs = list(zip(en_variants, zh_variants))
    elif len(en_variants) > 1 and len(zh_variants) == 1:
        pairs = [(en_v, zh_variants[0]) for en_v in en_variants]
    elif len(en_variants) == 1 and len(zh_variants) > 1:
        pairs = [(en_variants[0], zh_v) for zh_v in zh_variants]
    else:
        # 两侧块数都 >1 且不相等（异常数据），保底按原文本处理
        pairs = [(en_value, zh_value)]

    out = []
    for en_v, zh_v in pairs:
        out.extend(_extract_single_without_tokens(en_v, zh_v))
    return out


def _extract_single_without_tokens(en_value, zh_value):
    """性别块展开后的单个文本提取。"""
    # $q/$r 内嵌问答优先解析（结构化切段，产出问题/选项 pair）
    qr_pairs = try_parse_qr(en_value, zh_value)
    if qr_pairs is not None:
        return qr_pairs

    # 按 ^ 拆分性别版本（^ 前是男版，后是女版）。
    # 注意：普通对话文本里的 * 运行时原样显示（Dialogue.cs:703 的 *→#$b# 替换仅限
    # $p 问答选项内部），提取侧不做 * 处理，与运行时保持一致。
    en_genders = en_value.split('^')
    zh_genders = zh_value.split('^')

    pairs = []
    if len(en_genders) == len(zh_genders):
        for en_g, zh_g in zip(en_genders, zh_genders):
            pairs.extend(_split_sentences(en_g, zh_g))
    else:
        pairs.extend(_split_sentences(en_value, zh_value))
    return pairs


def try_parse_qr(en_value, zh_value):
    """解析 $q/$r 内嵌问答（Dialogue 的对话内选项）。

    结构（按 # 切段后命令段与文本段交替）：
      [$]q <参数>#<问题>#$r <参数>#<选项1>#[$]r <参数>#<选项2>#...#<后续命令>#<后续文本>...
    运行时 getCurrentString() 返回问题文本，选项渲染成按钮（NPCDialogueResponse）。

    产出：问题 pair + 每个选项 pair + 问答区之后剩余文本的 pairs。
    中英段数不一致、问答位置错位等结构异常时返回 None（保底走原逻辑）。"""
    en_segs = en_value.split('#')
    zh_segs = zh_value.split('#')
    if len(en_segs) != len(zh_segs):
        return None

    qi = next((i for i, s in enumerate(en_segs) if s.strip().startswith('$q')), None)
    if qi is None:
        return None
    if not zh_segs[qi].strip().startswith('$q'):
        return None  # 中英问答位置不一致
    n = len(en_segs)
    if qi + 1 >= n:
        return None

    pairs = []
    # 问题段
    pairs.extend(_extract_single_without_tokens(en_segs[qi + 1], zh_segs[qi + 1]))

    # 选项段：$r 命令段与选项文本段交替，直到遇到非 $r 命令段
    i = qi + 2
    while i < n and en_segs[i].strip().startswith('$r'):
        if not zh_segs[i].strip().startswith('$r'):
            return None  # 选项数量/位置中英错位
        if i + 1 >= n:
            return None  # $r 后缺选项文本，结构不完整
        pairs.extend(_extract_single_without_tokens(en_segs[i + 1], zh_segs[i + 1]))
        i += 2

    # 剩余段（$q 前置内容 + 问答区之后的内容）拼接后走原逻辑
    rest_en = '#'.join(en_segs[:qi] + en_segs[i:])
    rest_zh = '#'.join(zh_segs[:qi] + zh_segs[i:])
    if rest_en.strip() and rest_zh.strip():
        pairs.extend(_extract_single_without_tokens(rest_en, rest_zh))
    return pairs


def _split_sentences(en_value, zh_value):
    """按 #$b# / #$e# 拆分句子。"""
    en_parts = SPLIT_RE.split(en_value)
    zh_parts = SPLIT_RE.split(zh_value)

    pairs = []
    if len(en_parts) == len(zh_parts):
        for en, zh in zip(en_parts, zh_parts):
            en_clean = clean_text(en)
            zh_clean = clean_text(zh)
            if en_clean and zh_clean:
                pairs.append((en_clean, zh_clean))
    else:
        en_clean = clean_text(en_value)
        zh_clean = clean_text(zh_value)
        if en_clean and zh_clean:
            pairs.append((en_clean, zh_clean))
    return pairs


def extract_mails():
    """提取信件中文译文：按 mailTitle 对齐 mail.json(英) 与 mail.zh-CN.json(中)，
    只保留中文译文（清理命令标记后），输出 { mailTitle: 整封中文正文 }。"""
    en_path = os.path.join(MAIL_DIR, 'mail.json')
    zh_path = os.path.join(MAIL_DIR, 'mail.zh-CN.json')
    if not os.path.exists(en_path) or not os.path.exists(zh_path):
        print(f'\n[mail] 跳过：未找到 mail.json / mail.zh-CN.json 于 {MAIL_DIR}')
        return

    with open(en_path, 'r', encoding='utf-8') as f:
        en = json.load(f)
    with open(zh_path, 'r', encoding='utf-8') as f:
        zh = json.load(f)

    output = {}
    skipped = 0
    for k, en_v in en.items():
        if not isinstance(en_v, str):
            skipped += 1
            continue
        zh_v = zh.get(k)
        if not isinstance(zh_v, str):
            skipped += 1
            continue
        zh_clean = clean_mail_text(zh_v)
        if zh_clean:
            output[k] = zh_clean

    apply_value_overrides(output, '信件')
    os.makedirs(os.path.dirname(MAIL_OUTPUT_FILE), exist_ok=True)
    with open(MAIL_OUTPUT_FILE, 'w', encoding='utf-8') as f:
        json.dump(output, f, ensure_ascii=False, indent=2)

    print(f'\n[mail] 提取完成：{len(output)} 封信件中文译文（跳过 {skipped}）')
    print(f'  输出：{MAIL_OUTPUT_FILE}')
    if output:
        sample_k = next(iter(output))
        print(f'  样本 [{sample_k}]:')
        print(f'    {output[sample_k][:120]}...')


def extract_secret_notes():
    """提取秘密笔记/日记残页中文译文：按编号 key 对齐 SecretNotes.json(英) 与 .zh-CN.json(中)，
    图片条目（! 开头）跳过，只保留中文译文（清理标记后），输出 { 编号: 中文文本 }。
    编号即 LetterViewerMenu(int) 构造的 secretNoteIndex（Mod 按 key 精确查询，无文本歧义）。"""
    en_path = os.path.join(SECRET_NOTES_DIR, 'SecretNotes.json')
    zh_path = os.path.join(SECRET_NOTES_DIR, 'SecretNotes.zh-CN.json')
    if not os.path.exists(en_path) or not os.path.exists(zh_path):
        print(f'\n[secret_notes] 跳过：未找到 SecretNotes.json / SecretNotes.zh-CN.json 于 {SECRET_NOTES_DIR}')
        return

    with open(en_path, 'r', encoding='utf-8') as f:
        en = json.load(f)
    with open(zh_path, 'r', encoding='utf-8') as f:
        zh = json.load(f)

    output = {}
    stats = {'images': 0, 'skipped': 0, 'no_zh': 0}
    for k, en_v in en.items():
        if not isinstance(en_v, str) or not en_v:
            stats['skipped'] += 1
            continue
        if en_v.startswith('!'):
            stats['images'] += 1  # 图片笔记：!image <图集索引>，渲染 SecretNotesImages，无文本
            continue
        zh_v = zh.get(k)
        if not isinstance(zh_v, str):
            stats['no_zh'] += 1
            continue
        zh_clean = clean_secret_note_text(zh_v)
        if zh_clean:
            output[k] = zh_clean

    apply_value_overrides(output, '秘密笔记')
    os.makedirs(os.path.dirname(SECRET_NOTES_OUTPUT_FILE), exist_ok=True)
    with open(SECRET_NOTES_OUTPUT_FILE, 'w', encoding='utf-8') as f:
        json.dump(output, f, ensure_ascii=False, indent=2)

    print(f'\n[secret_notes] 提取完成：{len(output)} 条文本笔记'
          f'（图片 {stats["images"]} 跳过，非字符串 {stats["skipped"]}，无中文 {stats["no_zh"]}）')
    print(f'  输出：{SECRET_NOTES_OUTPUT_FILE}')
    if output:
        sample_k = next(iter(output))
        print(f'  样本 [{sample_k}]:')
        print(f'    {output[sample_k][:120]}...')


# ===== 引号感知切分（模拟游戏 ArgUtility.SplitQuoteAware） =====
# 事件脚本的命令按 '/' 分隔，文本参数用双引号包裹：speak Abigail "文本"
# 游戏解析时分两级：先按 '/' 切命令（保留引号，文本里的 '/' 不切分），
# 再按空格切参数（剥引号，\" 还原成 "）。提取必须镜像同样的行为。

def split_quote_aware(text, delimiter, keep_quotes=False, trim=False, remove_empty=True):
    """引号感知切分。keep_quotes=True 保留引号字符（命令级），False 剥引号并把 \\" 还原为 "（参数级）。"""
    parts = []
    cur = []
    in_quote = False
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if c == '\\' and i + 1 < n and text[i + 1] == '"':
            cur.append('\\"' if keep_quotes else '"')
            i += 2
            continue
        if c == '"':
            in_quote = not in_quote
            if keep_quotes:
                cur.append(c)
            i += 1
            continue
        if c == delimiter and not in_quote:
            parts.append(''.join(cur))
            cur = []
            i += 1
            continue
        cur.append(c)
        i += 1
    parts.append(''.join(cur))
    if trim:
        parts = [p.strip() for p in parts]
    if remove_empty:
        parts = [p for p in parts if p]
    return parts


# ===== 事件脚本解析 =====
# 事件数据 value 是命令串（前置条件在 key 里）：nightTime/..../speak Abigail "文本"/pause 500/...
# 四类文本命令（Event.cs 静态命令方法，参数下标按 ArgUtility 约定）：
#   speak <NPC> <文本>            → Dialogue → DialogueBox 角色路径
#   message <文本>                → DialogueBox 文本路径（Game1.drawDialogueNoTyping）
#   textAboveHead <NPC> <文本>    → 头顶气泡（不走 DialogueBox）
#   quickQuestion <问题>#<选项>#...(break)<反应命令组按答案分组，组内命令按 \ 分隔>
#       反应组里可能嵌套 speak/message，递归解析（Event.cs:15954 Split("\\")）
EVENT_TEXT_CMD_ARG_INDEX = {'speak': 2, 'message': 1, 'textAboveHead': 2}


def parse_event_texts(script):
    """解析事件脚本，按出现顺序返回 [(命令类型, 文本)]。"""
    texts = []
    for cmd in split_quote_aware(script, '/', keep_quotes=True, trim=True):
        texts.extend(_parse_event_command(cmd, 0))
    return texts


def _parse_event_command(cmd, depth):
    if not cmd:
        return []
    name = cmd.split(' ', 1)[0].strip()
    if name in EVENT_TEXT_CMD_ARG_INDEX:
        args = split_quote_aware(cmd, ' ', keep_quotes=False)
        idx = EVENT_TEXT_CMD_ARG_INDEX[name]
        if len(args) > idx and args[idx].strip():
            return [(name, args[idx])]
        return []
    if name == 'quickQuestion' and depth < 3:
        body = cmd.split(' ', 1)[1] if ' ' in cmd else ''
        parts = body.split('(break)')
        out = []
        qa = [t.strip() for t in parts[0].split('#')]
        if qa and qa[0]:
            out.append(('qq_question', qa[0]))
        for ans in qa[1:]:
            if ans:
                out.append(('qq_answer', ans))
        for group in parts[1:]:
            for sub in group.split('\\'):
                sub = sub.strip()
                if sub:
                    out.extend(_parse_event_command(sub, depth + 1))
        return out
    return []


def extract_events():
    """提取事件文本：按地点文件对齐 EN/ZH，事件内按命令顺序配对。
    中英文本列表长度或命令类型不一致的事件跳过并记录（结构不对齐，无法安全配对）。"""
    output = {}
    stats = {'files': 0, 'events': 0, 'pairs': 0,
             'skipped_no_zh': 0, 'events_misaligned': 0, 'events_overridden': 0}
    misaligned = []

    for filename in sorted(os.listdir(EVENTS_DIR)):
        if not filename.endswith('.json') or LANG_SUFFIX_RE.search(filename):
            continue
        zh_path = os.path.join(EVENTS_DIR, filename[:-5] + '.zh-CN.json')
        if not os.path.exists(zh_path):
            stats['skipped_no_zh'] += 1
            continue

        with open(os.path.join(EVENTS_DIR, filename), 'r', encoding='utf-8') as f:
            en_data = json.load(f)
        with open(zh_path, 'r', encoding='utf-8') as f:
            zh_data = json.load(f)
        stats['files'] += 1

        for event_id, en_script in en_data.items():
            zh_script = zh_data.get(event_id)
            if not isinstance(en_script, str) or not isinstance(zh_script, str):
                continue
            stats['events'] += 1
            en_texts = parse_event_texts(en_script)
            zh_texts = parse_event_texts(zh_script)
            if len(en_texts) != len(zh_texts) or any(
                    a[0] != b[0] for a, b in zip(en_texts, zh_texts)):
                # 结构不对齐：先查手工对齐补丁（官方本地化增删内容的事件，人工核对文本对）
                pairs = None
                for okey, opairs in EVENT_ALIGNMENT_OVERRIDES.items():
                    oloc, oeid = okey.split('#', 1)
                    if filename[:-5] == oloc and event_id.startswith(oeid):
                        pairs = opairs
                        break
                if pairs:
                    stats['events_overridden'] += 1
                    for en_raw, zh_raw in pairs:
                        for en_clean, zh_clean in extract_pairs(en_raw, zh_raw):
                            if en_clean and zh_clean and en_clean not in output:
                                output[en_clean] = zh_clean
                                stats['pairs'] += 1
                    continue
                stats['events_misaligned'] += 1
                misaligned.append(f'{filename[:-5]}#{event_id}')
                continue
            for (_, en_t), (_, zh_t) in zip(en_texts, zh_texts):
                for en_clean, zh_clean in extract_pairs(en_t, zh_t):
                    if en_clean and zh_clean and en_clean not in output:
                        output[en_clean] = zh_clean
                        stats['pairs'] += 1

    apply_value_overrides(output, '事件')
    os.makedirs(os.path.dirname(EVENTS_OUTPUT_FILE), exist_ok=True)
    with open(EVENTS_OUTPUT_FILE, 'w', encoding='utf-8') as f:
        json.dump(output, f, ensure_ascii=False, indent=2)

    print(f'\n[events] 提取完成：{stats["pairs"]} 条（事件 {stats["events"]} 个，'
          f'结构不对齐跳过 {stats["events_misaligned"]} 个，手工补丁 {stats["events_overridden"]} 个，'
          f'无中文文件 {stats["skipped_no_zh"]} 个）')
    if misaligned:
        print(f'  不对齐事件（最多列 10 个）: {misaligned[:10]}')
    print(f'  输出：{EVENTS_OUTPUT_FILE}')
    return output


# ===== 信纸式文本（Notes / StringsFromMaps / 精选 key） =====
# 与对话式（extract_pairs）的差异：
#   - ^ 是换行不是性别切换：整句保留不拆分（与 mails 一致）
#   - 运行时 \n 先被替换成 ^（Farm.cs:1126 对 Farm_GrandpaNote 的处理）
#   - [letterbg]/[textcolor] 标签被 ApplyCustomFormatting 消费后移除，提取时同步剥掉
#   - {0}/{1} 模板占位符保留原形（Mod 端正则匹配 + 语义替换）
#   - %% 保留（信纸语境里是 %revealtaste 命令的分隔符，运行侧不删，两侧对称）

def clean_letter_string(text):
    """信纸式文本清理（与 Mod 端 CtorText 查询侧的清理必须严格镜像）。"""
    text = text.replace('\r\n', '\n').replace('\n', '^')
    text = LETTER_TAG_RE.sub('', text)
    return text.strip()


def extract_letter_pair(en_text, zh_text):
    en_clean = clean_letter_string(en_text)
    zh_clean = clean_letter_string(zh_text)
    if en_clean and zh_clean:
        return en_clean, zh_clean
    return None


def extract_strings_tables():
    """提取 strings 表翻译。对话式表复用 extract_pairs（同 Dialogue 标记体系）输出 strings.json；
    信纸式表用 clean_letter_string（^ 换行 / 标签剥离 / {0}/{1} 模板保留）输出 letter_strings.json。"""
    dialogue_output = {}
    letter_output = {}
    bubble_output = {}
    stats = {'dialogue_pairs': 0, 'letter_pairs': 0, 'bubble_pairs': 0, 'skipped': 0}

    def load_table(table):
        with open(os.path.join(STRINGS_DIR, table + '.json'), 'r', encoding='utf-8') as f:
            en = json.load(f)
        zh_path = os.path.join(STRINGS_DIR, table + '.zh-CN.json')
        with open(zh_path, 'r', encoding='utf-8') as f:
            zh = json.load(f)
        return en, zh

    # 对话式：StringsFromCSFiles、Characters、SpeechBubbles → strings.json / bubble_templates.json
    for table in STRINGS_TABLES_DIALOGUE_STYLE:
        en, zh = load_table(table)
        for key, en_v in en.items():
            zh_v = zh.get(key)
            # SpeechBubbles 的带参条目（{0}=玩家名 {1}=农场名，运行时 LoadString 注入）单独输出：
            # 运行时显示文本已注入实际值，玩家名=农场名时精确匹配必然失败（v0.3.0 信纸模板同款
            # 歧义），走正则骨架匹配（Mod 端 GetBubbleText）
            is_bubble_param = table == 'SpeechBubbles' and ('{0}' in en_v or '{1}' in en_v)
            if not isinstance(en_v, str) or not isinstance(zh_v, str):
                stats['skipped'] += 1
                continue
            for en_clean, zh_clean in extract_pairs(en_v, zh_v):
                if en_clean and zh_clean:
                    if is_bubble_param:
                        if en_clean not in bubble_output:
                            bubble_output[en_clean] = zh_clean
                            stats['bubble_pairs'] += 1
                    elif en_clean not in dialogue_output:
                        dialogue_output[en_clean] = zh_clean
                        stats['dialogue_pairs'] += 1

    # 信纸式：Notes（失落之书页）、StringsFromMaps（地图告示）→ letter_strings.json
    for table in STRINGS_TABLES_LETTER_STYLE:
        en, zh = load_table(table)
        for key, en_v in en.items():
            if key in STRINGS_LETTER_EXCLUDE_KEYS:
                continue
            zh_v = zh.get(key)
            if not isinstance(en_v, str) or not isinstance(zh_v, str):
                stats['skipped'] += 1
                continue
            pair = extract_letter_pair(en_v, zh_v)
            if pair and pair[0] not in letter_output:
                letter_output[pair[0]] = pair[1]
                stats['letter_pairs'] += 1

    # 精选信纸 key（{0}/{1} 模板保留原形）→ letter_strings.json
    for table, keys in CURATED_LETTER_TABLES.items():
        en, zh = load_table(table)
        for key in keys:
            pair = extract_letter_pair(en.get(key, ''), zh.get(key, ''))
            if pair and pair[0] not in letter_output:
                letter_output[pair[0]] = pair[1]
                stats['letter_pairs'] += 1
            elif pair is None:
                print(f'  [strings] 警告：精选 key {table}:{key} 清理后为空')

    apply_value_overrides(dialogue_output, 'strings对话式')
    apply_value_overrides(letter_output, 'strings信纸式')
    apply_value_overrides(bubble_output, '气泡模板')
    for path, data in ((STRINGS_OUTPUT_FILE, dialogue_output),
                       (LETTER_OUTPUT_FILE, letter_output),
                       (BUBBLE_OUTPUT_FILE, bubble_output)):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, 'w', encoding='utf-8') as f:
            json.dump(data, f, ensure_ascii=False, indent=2)

    print(f'\n[strings] 提取完成：对话式 {stats["dialogue_pairs"]} 条 + 信纸式 {stats["letter_pairs"]} 条'
          f'（跳过非字符串 {stats["skipped"]}）')
    print(f'  输出：{STRINGS_OUTPUT_FILE}')
    print(f'  输出：{LETTER_OUTPUT_FILE}')
    return dialogue_output, letter_output


def report_conflicts(new_output, source_name, existing_path):
    """报告新数据与已有翻译文件的同 key 冲突（同英文不同中文）。
    运行时 Mod 按 dialogues → events → strings → letter_strings 顺序加载，先加载的优先。"""
    if not os.path.exists(existing_path):
        return
    with open(existing_path, 'r', encoding='utf-8') as f:
        existing = json.load(f)
    conflicts = [(k, existing[k], new_output[k]) for k in new_output
                 if k in existing and existing[k] != new_output[k]]
    print(f'\n[conflict] {source_name} 与 {os.path.basename(existing_path)} '
          f'重叠 {len([k for k in new_output if k in existing])} 条，其中冲突 {len(conflicts)} 条')
    for k, old_zh, new_zh in conflicts[:5]:
        print(f'  key: {k[:60]}...')
        print(f'    已有: {old_zh[:50]}')
        print(f'    新提: {new_zh[:50]}')


# ===== 自创翻译值覆盖应用 =====

def apply_value_overrides(output, label):
    """对提取产物应用 TRANSLATION_VALUE_OVERRIDES（自创翻译）。
    只覆盖已存在的 key；返回应用条数（供各域打印）。"""
    applied = 0
    for k, v in TRANSLATION_VALUE_OVERRIDES.items():
        if k in output and output[k] != v:
            output[k] = v
            applied += 1
    if applied:
        print(f'  [override] {label}: 应用自创翻译 {applied} 条')
    return applied


# ===== 官方中文缺失对照审计（--audit，只读不写） =====
# 统计三类「官方中文缺失对照」：
#   缺文件 — 英文文件存在而同名 .zh-CN.json 不存在（整文件无翻译）
#   缺 key — 英文有条目而中文文件里没有对应 key（官方中文缺条目）
#   照抄   — 中文与英文完全相同（官方未翻译、原样复制；Mod 显示英文，不算错但值得知道规模）
# 用于发现官方中文本地化的缺漏边界（如 Backwoods#6963327 删选项这类情况）。

def _audit_pair_files(label, directory, single=None):
    names = [single] if single else [
        f for f in sorted(os.listdir(directory))
        if f.endswith('.json') and not LANG_SUFFIX_RE.search(f)]
    file_missing, key_missing, copied = [], [], []
    for name in names:
        en_path = os.path.join(directory, name)
        zh_path = os.path.join(directory, name[:-5] + '.zh-CN.json')
        if not os.path.exists(en_path):
            continue
        if not os.path.exists(zh_path):
            file_missing.append(name[:-5])
            continue
        with open(en_path, 'r', encoding='utf-8') as f:
            en = json.load(f)
        with open(zh_path, 'r', encoding='utf-8') as f:
            zh = json.load(f)
        for k, v in en.items():
            if not isinstance(v, str) or not v.strip():
                continue
            zv = zh.get(k)
            if not isinstance(zv, str) or not zv.strip():
                key_missing.append(f'{name[:-5]}#{k[:36]}')
            elif zv.strip() == v.strip():
                copied.append(f'{name[:-5]}#{k[:36]}')
    print(f'\n[{label}] 缺文件 {len(file_missing)} / 缺key {len(key_missing)} / 照抄英文 {len(copied)}')
    for tag, items in (('缺文件', file_missing), ('缺key', key_missing), ('照抄', copied)):
        for item in items[:8]:
            print(f'  [{tag}] {item}')
        if len(items) > 8:
            print(f'  [{tag}] ……共 {len(items)} 条')
    return len(file_missing), len(key_missing), len(copied)


def run_audit():
    """--audit：官方中文缺失对照审计（只读分析，不写任何输出文件）。"""
    if not os.path.isdir(DIALOGUE_DIR):
        print('解包目录不存在，请先修改顶部占位路径后再运行。')
        sys.exit(1)
    print('===== 官方中文缺失对照审计 =====')
    sums = [0, 0, 0]
    sums = [a + b for a, b in zip(sums, _audit_pair_files('对话', DIALOGUE_DIR))]
    sums = [a + b for a, b in zip(sums, _audit_pair_files('事件', EVENTS_DIR))]
    for table in sorted(set(STRINGS_TABLES_DIALOGUE_STYLE)
                        | set(STRINGS_TABLES_LETTER_STYLE)
                        | set(CURATED_LETTER_TABLES)):
        sums = [a + b for a, b in zip(sums, _audit_pair_files(
            f'strings/{table}', STRINGS_DIR, single=table + '.json'))]
    sums = [a + b for a, b in zip(sums, _audit_pair_files('信件', MAIL_DIR, single='mail.json'))]
    sums = [a + b for a, b in zip(sums, _audit_pair_files('秘密笔记', SECRET_NOTES_DIR, single='SecretNotes.json'))]
    print(f'\n===== 审计汇总：缺文件 {sums[0]}，缺key {sums[1]}，照抄英文 {sums[2]} =====')


def main():
    # 预检查：占位路径未填或不存在时给出明确提示（替代裸堆栈）
    missing = []
    if UNPACKED_DIR == r"your_path" or not os.path.isdir(UNPACKED_DIR):
        missing.append(f'UNPACKED_DIR（游戏解包目录）：{UNPACKED_DIR}')
    if TRANSLATIONS_DIR == r"your_path":
        missing.append(f'TRANSLATIONS_DIR（输出目录）：{TRANSLATIONS_DIR}')
    elif not os.path.isdir(TRANSLATIONS_DIR):
        os.makedirs(TRANSLATIONS_DIR, exist_ok=True)
        print(f'[提示] 输出目录不存在，已自动创建：{TRANSLATIONS_DIR}')
    if missing:
        print('请先修改脚本顶部标注「← 改这里」的占位路径：')
        for m in missing:
            print(f'  - {m}')
        print('\n解包目录获取方式：用 StardewXnbHack 解包游戏 Content（得到 Characters/Data/Strings 等子目录）。')
        sys.exit(1)

    output = {}
    stats = {'files': 0, 'pairs': 0, 'skipped': 0}

    for filename in sorted(os.listdir(DIALOGUE_DIR)):
        if not filename.endswith('.json'):
            continue
        if LANG_SUFFIX_RE.search(filename):
            continue  # 跳过非英文文件

        en_path = os.path.join(DIALOGUE_DIR, filename)
        zh_path = os.path.join(DIALOGUE_DIR, filename.replace('.json', '.zh-CN.json'))

        if not os.path.exists(zh_path):
            stats['skipped'] += 1
            continue

        with open(en_path, 'r', encoding='utf-8') as f:
            en_data = json.load(f)
        with open(zh_path, 'r', encoding='utf-8') as f:
            zh_data = json.load(f)

        stats['files'] += 1

        for key in en_data:
            if key not in zh_data:
                continue
            en_value = en_data[key]
            zh_value = zh_data[key]

            if not isinstance(en_value, str) or not isinstance(zh_value, str):
                continue

            for en_clean, zh_clean in extract_pairs(en_value, zh_value):
                if en_clean not in output:  # 去重（保留第一条）
                    output[en_clean] = zh_clean
                    stats['pairs'] += 1

    apply_value_overrides(output, '对话')
    os.makedirs(os.path.dirname(OUTPUT_FILE), exist_ok=True)
    with open(OUTPUT_FILE, 'w', encoding='utf-8') as f:
        json.dump(output, f, ensure_ascii=False, indent=2)

    print(f"提取完成：")
    print(f"  处理文件：{stats['files']} 个（跳过无中文：{stats['skipped']}）")
    print(f"  提取翻译：{stats['pairs']} 条")
    print(f"  输出：{OUTPUT_FILE}")

    extract_mails()

    # 秘密笔记/日记残页翻译提取（按编号索引，独立文件，不进文本冲突报告体系）
    extract_secret_notes()

    strings_output, letter_output = extract_strings_tables()

    events_output = extract_events()

    # 冲突报告（运行时按 dialogues → events → strings → letter_strings 顺序加载，先加载的优先）
    report_conflicts(events_output, 'events', DIALOGUE_OUTPUT_FILE)
    report_conflicts(strings_output, 'strings', DIALOGUE_OUTPUT_FILE)
    report_conflicts(strings_output, 'strings', EVENTS_OUTPUT_FILE)
    report_conflicts(letter_output, 'letter_strings', DIALOGUE_OUTPUT_FILE)
    report_conflicts(letter_output, 'letter_strings', EVENTS_OUTPUT_FILE)
    report_conflicts(letter_output, 'letter_strings', STRINGS_OUTPUT_FILE)

    test_keys = [
        "Why, hello and welcome to our little community, dear!",
        "You can call me 'Granny' if you like.",
    ]
    print(f"\n验证示例（和之前手写的对照）：")
    for k in test_keys:
        if k in output:
            print(f"  [OK] {k}")
            print(f"       -> {output[k]}")
        else:
            print(f"  [MISS] 未找到：{k}")


if __name__ == '__main__':
    if '--audit' in sys.argv:
        run_audit()
    else:
        main()
