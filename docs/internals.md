# Bob 五笔 实现笔记

[README](../README.md) 讲怎么用，这份讲怎么实现：每个功能的判定落在哪个类型、为什么这么定、踩过什么坑。
改功能时记得同步设置「说明」页里的文案（`InfoPages.Usage`），那边写给用户看，容易和代码脱节。

## 目录

- `src/BobIme.Core` 码表加载、前缀查询、组码状态机、词序规则（`WordOrder`）。不碰窗口也不碰键盘，可以单测。
- `src/BobIme.Shell` 钩子、候选窗、符号面板、设置界面、配置读写（`AppSettings`）、光标定位、前台窗口事件（`FocusWatcher`）、退出请求（`QuitWatcher`，见「退出这条路上谁在问」）、SendInput 注入、检查更新（`UpdateChecker` 查、`UpdateFlow` 是设置「关于」页里那条链接的动作、`UpdateNotice` 是启动后的自动检查与气泡提示）、语音输入（`Speech/`：触发键状态机、麦克风采集、豆包实时/一句话识别、浮层，见「语音输入」）、翻译（`Translate/`：火山方舟大模型客户端、本机 PaddleOCR 与必应网页翻译 / 微软翻译 / 讯飞机器翻译客户端及各自凭据（必应网页翻译免 Key、无凭据）、截图框选层、译文覆盖层与提示条、翻译窗口，见「翻译」）、设置「帮助」「说明」「关于」三页的文本与排版（`InfoPages`，帮助页正文是内嵌的 `docs/translate-credentials.md`）、托盘常驻（右键菜单：符号输入、启用输入法、启用语音输入、截图翻译、翻译…（这两项只在启用翻译时显示）、标点档二选一、输入档四选一、设置…、退出）。
- `tests/BobIme.Core.Tests` 单测。它同时引用 Core 和 Shell，两边都不走接口，所以被单测摸到的逻辑一律得是 `public`。
- `tools/BobIme.Probe` 命令行敲码工具，调编码、看候选顺序用。
- `tools/BobIme.Icons` 从源图生成 `assets\*.ico`，带水印裁剪和徽章包围盒测量。
- `data/dict` 两份码表，见下。
- `installer` Inno Setup 脚本和出包脚本。
- `.github/workflows/release.yml` 推 `v*` 标签就出安装包并发 Release。

## 码表

| 文件 | 来源 | 列 | 说明 |
| --- | --- | --- | --- |
| `jidian86.tsv` | 极点 86 词库（rime-wubi86-jidian 主表 + 扩展表） | `词\t码` | 91462 条，五笔最长 4 码 |
| `pinyin_base.tsv` | rime-ice `base` + `8105` + `41448` | `词\t拼音\t词频` | 395529 条，拼音连写最长 16 字母 |

两份都不入库前先过一遍规则：

- 挂在编码上的中文标点、声调符号、私用区字符一律不加载。中文标点由标点档换键输出、不靠词条，
  这些词条只会变成空白候选，还白占 `cobd`、`nhty`、`xyxy` 这类正常编码位。
- 单个拉丁字母词条也不加载：`ā á ǎ à a` 整块挂在 `copa`、`copu` 上，
  `cosx` 上只留一个 `π`。
- 日语假名整块不加载：平假名挂在 `cojp`、片假名挂在 `copj`。
- `cop*` 那一块剩下的就是 `勹 灬 冫 艹 屮` 这类部首字，是要打生僻字的底子，暂时留着。
- 五笔表是把 rime 的 `*.dict.yaml` 去掉 yaml 头和权重列拼起来的：主表在前、扩展表在后，同一个「词+码」只留先出现的。
  同码内的行序就是候选次序（`CodeTable` 按行号排，源表内部本来就按权重降序），所以转换时绝不重排。
  重新生成用 `perl tools/conv_wubi.pl <输出> <源表...>`。
- 拼音三张源表合并成一个 TSV：音节列去掉空格、带词频列但词频低于 100 的丢掉、
  词长超过 8 字或码长超过 16 字母的丢掉，同形同码只留词频高的那条。
  重新生成用 `perl tools/conv_pinyin.pl <输出> <源表...>`。

## 混输规则

混合输入档下一次按键同时查两套码表，候选按「五笔段在前、拼音段在后」拼成一页
（纯五笔、纯拼音档只挂一套表，名额全给那一套）：

- **五笔只出第一页那半页（`PageSize` 9 时 5 个），用光封顶，之后整列都是拼音**
  （2026-12-02 用户定：「五笔只做 5 个候选，往后全是拼音」——混输里五笔深处的重码他肯定不翻）。
  第一页没占满的名额顺延给拼音；纯五笔/纯拼音档只挂一套表，全量往下翻，不受此限。
- 五笔表按码长分带二分查，简码先出；拼音表按首字母切成 26 桶、桶内词频降序，一次按键只扫前缀
  所在的桶（最大 3.6 万条），所以不给扫描设上限：`pofang` 的「破防」全局词频排在 7.9 万位也出得来。
  实测多数前缀在 0.2 ms 以内，最坏一次按键 1 ms（`tangping` 整桶扫完才 4 条命中）。
- **两本表都分四段出：常用单字 → 词组 → 生僻单字 → 图标**（2026-11-30 按用户要求改成，没留开关）：
  「常用」的判据是 GB2312 一、二级汉字集（`BobIme.Core.CommonChars`，6763 字，内置在源码里），
  集合外的单字算生僻，压到词组后面；增补平面的字写成一代理对，一律按生僻。
  不是汉字的单字符（词库表尾挂的 emoji、西里尔字母这类）再压到生僻字后面垫底。
  四段各自维持原本那一套次序，所以五笔的「简码先出」和拼音的「桶内词频降序」一条没丢；
  拼音段内再按「码是否敲满」分两档，见下条。
  起因是 1.1.10 的「单字先出」把「寯」排到了「空调」前面（pwym），拼音侧更狠：
  `gui` 的 188 个生僻单字把「规范」这类高频词组埋到缓存之外，等于打不出来；
  图标那条是 `ftha` 的 🐯 挤在老虎前面。现在 `pwym` 先出空调、`ftha` 先出考虑和老虎。
  汉字判据按码位分块：基本区、扩展 A、兼容汉字、扩展 B–I 与兼容补充、扩展 G/H
  ——拼音表里有扩展 H 区的字，只按 `char` 代理对判会把它们错当图标。
  实现分两路：五笔跨带没法预排，查询时一次遍历分四堆再拼（`Collect` / `Merge`）；拼音桶在加载时
  就按四段排好（`Arrange`），查询顺序扫到凑够缓存条数（108）就停。按键耗时以 `--check` 为准：
  2026-12-02 缓存放宽、五笔封顶后 Release 实测 0.646 ms/键（`v` 前缀，最贵的一档）。
  分页名额照旧，只是第 1 页先被常用单字和词组填满。
- **拼音段内还分两档：码正好敲满输入的一组先出，更长的码按词频在后**（2026-11-30 用户反馈 `pi`：
  「应该是皮，为什么前面是平、片」——平是 `ping`、片是 `pian`，词频 143 万 / 86 万，压过 `pi` 码词频
  48.8 万的皮）。所以每条拼音桶记住四段边界（`Arrange` 返回 `Bounds`），查询时每段扫两遍：
  先挑 `Code == 输入` 的，再挑更长的码；打 `zh` 这种半截声母没有精确码，退化成纯词频序，行为不变。
  段与段之间仍是常用字→词组→生僻→图标（`yue` 的精确码生僻字「玥」不会越过词组「约会」）。
  代价是每段多一遍长度比较的全扫，Release 实测每键 0.435 → 0.567 ms（`--check` 的 v 前缀基准）。
- 编码超过 4 个字母后五笔表自然无解，这一段就只剩拼音候选。
- 一次按键的缓存至少 100 条（`MinCachedCandidates`，按页大小取整，9 条一页时是 12 页），
  翻页键（默认 `[` / `]`，设置里可换成四组）前后翻；混输时五笔在第一页用掉半页就封顶，
  第 2 页起满页 9 条全归拼音。2026-12-02 从 5 页（45 条）提到这个数，起因是混输打 `yu`
  出不来「誉」：当时拼音侧每页只拿 4 席，45 条缓存只装得下前 20 个拼音候选，第 22 位的誉
  翻到底也翻不到；现在五笔封顶加缓存放宽，誉在混输第 3 页第 9 位（纯拼音档也是第 3 页）。
  候选条编码右侧标「2/12」，只有一页时不标。翻到边界也照样吃掉这两个键，
  免得落到「其他按键」分支把首选顺手顶上屏、还漏一个翻页字符进目标程序。
- 鼠标点页码右边的 `◀ ▶` 走的是同一条路（`ImeController.TurnPage`），热区 26×30
  ——往下把行间那点空也吃了，不然 20px 高的一点根本点不中；画出来的那一格只占
  编码行，和页码数字齐高，居中到整块热区会看着像往下坠。悬停有底色，
  到边界的那一档置灰且不响应。
- 窗口位置只在起新编码（窗口刚露出来或前台换过程序）时按光标重定位；编码往下打、翻页都不动位置：
  光标在组码期间不会动，每键重定位等于每键一次跨进程光标查询（无系统光标的程序走 UIA，
  游戏和浏览器里一次几十到几百毫秒），快打时主线程被这些查询拖住，候选窗就滞后、乱跳。
  不定位的那条路只过一次 `CaretLocator.Keep`，把变宽后的右缘夹回工作区。
  刷新本身也在消息队列里合并：队列里已有一条刷新就不再加，执行时现读最新编码，
  快打时中间那几码的测宽、重绘直接并掉。
  箭头排在编码和页码后面，不贴窗口右缘——贴右缘的话宽度一变它就跟着跑。
- 唯一全码命中且整套候选只剩一条时才自动上屏，拼音段还有候选就不抢；但四码不算，
  四码一律等空格确认（`AutoCommitCodeLimit`）。看的是整段命中数，不是当前页条数，
  否则一页只剩一条就会把抢上屏带回来。
- 候选条上不给拼音段写标签：整段降成次要灰、前面点一个间隔点，比「｜拼音」两个字安静。
  两段是分开两次画的，拼音段的起点 x 就是五笔段量出来的宽度。

## 输入档

托盘右键菜单下半组四选一：英文输入 / 五笔输入 / 拼音输入 / 混合输入，选中项前面是实心圆点。

- 英文档就是中文模式关掉（`ImeController.ChineseMode = false`），和左 Shift 单敲是同一个状态，
  两边切换圆点都会跟着走；另三档决定挂哪套码表。
- 码表档就是 `ImeEngine.ActiveSource` 设成 `Wubi`、`Pinyin` 或 `null`（混输）。
  候选名额分配和码长上限都跟着挂上的表走——纯五笔四位顶满，纯拼音能连写到 16 个字母。
- 换档会丢掉手上半截编码：编码规则变了，留着只会拼错。
- 点档位顺手把总开关开回来，免得点完打字没反应像是坏了；「启用/停用输入法」热键（默认 `Ctrl+Space`）
  和菜单顶部的「启用输入法」勾选项改的是同一个 `ImeController.Enabled`，勾选状态在 `SyncStatus` 里跟着同步。
- 圆点不另外记账，只看控制器现在的 `ChineseMode` 和 `ActiveSource`，所以不会出现
  按了 Shift 而菜单还亮着旧档的情况。
- 没找到拼音码表时，拼音输入和混合输入两项置灰不可选，启动时直接停在五笔输入档。

## 钩子与注入事件

`LowLevelKeyboardHook.Proc` 跑在装钩子的 UI 线程上，只做翻译和吞键记账，上屏/刷窗用 `Post` 丢回消息循环。

- **只跳过自家注入事件**：上屏走 `TextInserter.SendText`（`SendInput` 的 Unicode 事件），
  每个事件的 `dwExtraInfo` 打着 `Native.SelfInjectedTag`（`0x424F4249`，ASCII `BOBI`）。
  钩子回调里 `raw.dwExtraInfo == SelfInjectedTag` 的事件原样放行、不过 `OnKeyDown` / `OnKeyUp`，
  否则自己送出的字会被钩子当按键再吃一遍。
- **不能见 `LLKHF_INJECTED` 就跳**：RustDesk 这类远程控制软件转发的键盘、辅助工具注入的按键全带注入位。
  2026-12-18 晚 1.1.15 / 1.1.16「装完打不出中文」查了半天，真相就是钩子按注入位把这些键全跳了——
  人坐在机器前用硬件键盘正常，远程时就哑（`--cm` 进程在会话 1 里转发键盘）。现在只认 `dwExtraInfo` 标记，
  别家注入的照常走输入法；`HookInjectionTests` 和 `TextInserter.Key` 的标记有单测守着。
- 挂钩子的进程自己用 SendInput 上屏前，记得别给 `dwExtraInfo` 填别的值——不带 `SelfInjectedTag` 的
  Unicode 事件会被自己的钩子当按键处理（`KEYEVENTF_UNICODE` 的 `vkCode` 是 0，走「其他按键」分支）。
- **临时放行窗口**：`LowLevelKeyboardHook.AddPassThrough(hwnd)` 把截图框选层、译文覆盖层和提示条挂进 `_passThrough` 名单，
  `Capturing()` 在前台是 `CaptureOwner` 或名单里的窗口时为真——这些窗口在前台时按键全归窗口自己，不进输入法，
  也不会在里面被翻译快捷键再点一遍。翻译窗口**不**放行：里面还要用输入法打字，快捷键靠 `Program.OnKeyDown` 先问 `_translate` 再给 `_controller` 照常生效。
  放行不等于什么都不记：修饰键账本（`_downModifiers`）在 `Capturing()` 之前照记，已吞过的键抬起仍旧吞掉，
  `OnKeyUp` 回调也照发——不然 Ctrl/Alt 在放行窗口里松开后账本里一直留着「还按着」，回到普通窗口打字全被当成组合键；
  语音的 `_ignoreUntilUp`、翻译的 `_heldVk` 同样靠这次 keyup 清掉。
- **抬起丢了不赖死**：钩子回调超过 `LowLevelHooksTimeout` 被系统跳过、锁屏/UAC 换桌面等情况下 keyup 收不到，
  `_swallowed` 和翻译的 `_heldVk` 会留着「还按着」的记号，下一次同键按下被吞掉却没反应（用户报的「按 Alt+D 没反应」）。
  两处用同一口径的时间兜底（`LowLevelKeyboardHook.RepeatGapMs = 1500`）：系统自动连发两次 keydown 最多隔约 1 秒
  （首次延迟上限 1 s、间隔上限 0.4 s），`_swallowedAt` 记每次吞键/连发的时间，隔了 1.5 秒以上才来的同键按下当成新按下
  （`Unswallow` 后重新走 `OnKeyDown`，连发间隔内的照旧吞掉并刷新时间）；`TranslationManager._heldVk` 配 `_heldDownAt`
  同样超时就重新派活（`TryArm`）。单测：`HookInjectionTests.Swallowed_key_recovers_when_its_keyup_was_missed`、
  `TranslateTests.Hotkeys_ReArmOnNewPressAfterMissedKeyUp`、`TranslateTests.AltHotkey_RecoversAfterMissedKeyUpThroughTheRealHook`。
- **纯 Alt 组合键先扣物理 Alt**：快捷键设成 `Alt+D` 时，旧钩子先把物理 Alt 按下放给了目标程序，后面只吞 D，
  记事本等目标只收到一个孤零零的 Alt，于是弹出菜单字母提示（目标进入菜单模式）。现在只要当前有生效的
  「Alt 不带 Ctrl」组合键（`KeyBinding.IsPlainAltCombo`，可再带 Shift），`Program.ShouldDeferAlt` 就返回 true：
  翻译（启用的截图翻译/翻译窗口快捷键）、语音（启用的触发键）、`ImeController` 当前有效的切换键
  （停用热键始终有效；启用中英切换；仅中文模式下有标点切换）。Alt 按下仍先走一遍 `OnKeyDown`
  （语音单敲等照常吞键），没被吞就由钩子扣住（`_swallowed` + `AltDeferState.Pending`），目标完全收不到：
  - 下一个非修饰键 `OnKeyDown` 命中（如 Alt+D）→ `Claimed`，该键及连发、抬起和物理 Alt 抬起全部吞掉，目标零消息。
  - 未命中（如 Alt+E）→ 放行该键前用带 `SelfInjectedTag` 的 `SendInput` 补一个 Alt 按下，再放行当前键，进入 `Replayed`；
    物理 Alt 抬起照常放行，目标收到完整的 Alt+E 组合（菜单/助记符行为保持原样）。
  - 扣着 Alt 时物理 Alt 直接抬起（单按 Alt）→ 补发一对 Alt 按下/抬起（`Replayed` 同批发送），菜单模式照常激活。
  - `Ctrl+Alt` 不扣（Ctrl+Alt 不会进菜单）；另外 `AltDown` 改从 `_downModifiers` 账本推导而不是只看 `raw.flags`，
    因为 Ctrl 按着时系统给 Alt 的 `LLKHF_ALTDOWN` 位是缺的。
  - Alt 扣着时按 Shift：若当前没有带 Shift 的 Alt 快捷键（`IsShiftedPlainAltCombo` / `Program.ShouldDeferAltWithShift` 为假），
    在放行 Shift 前先补 Alt 按下，`Alt+Shift` 切输入语言仍是完整组合；若用户把某快捷键绑成 `Alt+Shift+X`，则继续扣着等主键。
  - 钩子同时装 `WH_MOUSE_LL`：调用 `MouseProc` 时处于 `Pending/Claimed` 且前台不是放行窗口，遇鼠标按键或滚轮就在鼠标事件前补 Alt 按下，
    `Alt+点击`/`Alt+滚轮` 照常生效。
  - 放行窗口分支只做状态清理不补发裸 Alt（`HandleAltKeyUp(deliverBare: false)`），避免 Alt 泄漏进框选层/覆盖层。
  - `DeferAlt.Pending` 期间修饰键（Ctrl/Shift/Win）照常放行；补发的 Alt 全部带 `SelfInjectedTag`，钩子会直接放行。
    单测见 `HookInjectionTests`（扣住/放行/裸 Alt/连发/`Ctrl+Alt`/Shift/鼠标）与 `ImeControllerTests`/`TranslateTests`/`SettingsTests`；
    临时探针用真实钩子和 `SendInput` 核过 `match`（目标零消息、`GUITHREADINFO flags=0`）、`unmatched` 补 Alt 后收到完整组合、
    `bare` 复现菜单模式、原生菜单 `Alt+E` 打开、`Alt+F4` 关闭表单、`Alt+Tab` 切窗、`Alt+Shift` 的 Alt 先于 Shift 到达、
    绑定的 `Alt+Shift+D` 目标只收到裸 Shift、`Alt+点击` 时鼠标消息里 `altDown=True`。

## 按程序定档

设置里一张规则表 `WindowRules`，一行一个程序，三列：程序名、档位（英文档 / 中文档）、整窗放行。
中文档只把中文模式打开，码表档仍旧用当前那一档——`ActiveSource` 在英文档期间没被动过，
所以顶回中文就是回到用户自己那套五笔/拼音/混合。表里没有的窗口不插手。

- 换前台窗口用 `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` 听，不轮询：切窗口不多，但每次都得当场办完，
  晚了的话用户敲下的第一个字母已经进了候选窗。回调跑在自家消息循环上（`WINEVENT_OUTOFCONTEXT`），
  所以 `_held` 不用加锁。`FocusWatcher` 只管把新前台句柄递出来，进程名和换档都在 `ImeApplicationContext`。
- 进程名取 `GetWindowThreadProcessId` → `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` →
  `QueryFullProcessImageNameW`（`WindowInfo.ExeName`）。以管理员权限运行的程序读不到路径，
  那种窗口本来也收不到钩子的按键（UIPI），规则表对它们同样无从生效。
- 比对和整理都在 `WindowRule`：程序名只认文件名、忽略扩展名与大小写、两边都去空白，所以填 `wow`、
  `Wow.exe`、贴进来的完整路径算同一个；`Normalize` 顺手去重并截到 `Max`（32）条，
  `Duplicates` 单独给设置界面用——保存时撞车要提示，不能悄悄丢掉后一条。
  存文件的短记号是 `程序名:档位`，放行再缀 `+pass`（省略档位的 `wow+pass` 同样认）。
  旧文件没有这个后缀，`Parse` 按未放行处理，不需要迁移。
- 勾选整窗放行的行走另一条路：不参与档位判断，只把前台闸门置成 `ForegroundGate.PassThrough`。
  闸门位于 `OnKeyDown` / `OnTapKey` 最前面，早于三条切换键的比对——放在后面等于仍把切换键吞掉再交还，
  程序照样收不到；单敲切档（`OnTap`）在整窗放行、看不见的前台、非文本焦点下同样不响。
  前台对按键的处置统一成一个四态枚举 `ForegroundGate`（`Compose` / `PassThrough` / `Hidden` / `NonText`），
  只跟随真正的前台窗口整值改写，不会留下旧布尔标志：自家窗口和 shell 窗口不参与换档，但要回到 `Compose`
  并把语义闸门松开，否则在游戏里打开设置界面就填不进程序名。它在钩子回调线程只读、在消息循环整值改写，
  跟 `_held` 一样不用加锁。进入不放行的三档统一走 `EnterBlocked`：换了状态就先 `_controller.Reset()`
  并 `HideComposition()`，丢掉未完成的编码，避免切出后由某个键顶上屏。
  档位不做替换：用户进入之前是什么档，出来还是什么档。
  这项针对自行占用 `Ctrl+Space`、单敲 Shift 的程序；与「英文档」的区别是英文档仍旧会吞掉这两个键。
  保存设置后用 `GetForegroundWindow()` 重算一次（`ApplySettings`），改表不必等下一次切窗口。
- **远程控制查看窗口自动整窗放行**（`RemoteViewer.IsViewer`，2026-12-20）：`ApplyForeground` 在规则表整窗放行之后、
  语义闸门之前多问一句——`rule is null && RemoteViewer.IsViewer(exeName)` 就 `EnterBlocked(PassThrough)`、
  `_gateArmed = false`，日志「远程控制窗口自动放行，闸=整窗放行」。名单（`WindowRule.Key` 折算过的程序名）：
  rustdesk、todesk、anydesk、sunloginclient（向日葵）、teamviewer、vncviewer、tvnviewer、moonlight、parsecd。
  为什么要有这条：坐在 A 机用 RustDesk 看/控 B 机时，A 机的前台是 RustDesk 的查看窗（`rustdesk.exe`，
  Flutter 的 `FLUTTER_RUNNER_WIN32_WINDOW`）；它在 UIA 里焦点元素只报 Pane（50033）、没有 TextPattern，
  `FocusGate` 把 Pane 归在放行里，A 机的 BobIme 于是进组码——敲的字母被 A 机截走组码，根本发不到 B 机，
  页面里当然没有字；候选窗在 Flutter 窗里既没系统光标也没 TextPattern，退到鼠标锚 `GetCursorPos()+(0,24)`，
  鼠标停在左上角就弹到屏幕左上角。证据在本机自己的日志里：12-19 本机当控制端时 `input-2026-12-19.old.log` / `.log`
  共 37 条提到 rustdesk.exe 的日志行，其中 33 条是 `类=FLUTTER_RUNNER_WIN32_WINDOW：语义闸门装，闸=组码`，
  22:00:31 与 22:02:03 紧跟 `焦点判定 放行（控件类型 50033，0 ms）→ 闸=组码`。往 B 机发的键照旧走注入钩子
  （1.1.17 起照收 `LLKHF_INJECTED`），B 机的 BobIme 正常组码、候选贴在 B 机光标旁（远程画面里看得见）。
  整窗放行后控制端连单敲切档也不响（闸≠组码被拦），只有被控端的输入法跟着切，两边不再一起跳档。
  规则表里给该程序单独写了规则时以表为准（`rule is not null` 不走自动放行；想覆盖成 `rustdesk.exe:chinese+pass` 或去掉放行都行）。
  `mstsc.exe` / `msrdc.exe` 故意不在名单：RDP 客户端自己转发本地输入法的组码上屏，放行反而在没装中文输入法的机器上打不了中文。
  单测 `SettingsTests` 新增 17 条（`RemoteControlViewers_AreRecognised` / `OtherPrograms_AreNotRemoteViewers`），**708 测试通过**。
- 目标档在 `ModeOnTarget`：查表拿到那一条的档位，英文档给 `InputMode.English`，中文档给「中文模式开着、
  码表档原样」，表里没有就返回 `null` 不插手。一个程序在表里只有一条，所以不存在两张名单那种谁说了算的问题。
- 表里的程序获得焦点：`ModeOnFocus.ShouldApply` 决定要不要切——不在目标档、而且这个窗口不是刚才顶过档的那一个才切。
  切之前用 `_held ??= CurrentMode` 记下用户自己那一档（只在第一次顶档时记，表里两个程序来回切不能被上一个窗口顶的档盖掉）、
  把顶上来的那档记进 `_forced`、把窗口句柄记进 `_forcedWindow`。
  同一个窗口再报一次事件不重顶，用户在里头手动切过的那一次才留得住。离开表：`ModeToRestore` 只在
  当前还是 `_forced` 那一档时才还 `_held`，用户在窗口里手动切过就以他那次为准，不覆盖。
  这里踩过一次坑：原来用「`_held` 是不是空」当闸门，WoW（英文档）↔ 微信（中文档）来回切时，
  进微信把 `_held` 记成了英文档，第二次进 WoW 就被这道闸门挡掉、再也不顶英文；
  记事本不在表里、走的是「离开表」那条会把 `_held` 清空，所以只有两张规则之间才复现。
- 自家窗口（设置界面、消息框、候选窗）一律跳过：它们是弹出来给人打字的，
  跟着规则表走会把用户正在填的内容搅掉。
- 任务栏、托盘溢出、开始菜单、桌面这类 shell 窗口也跳过（`ShellWindows.IsShell` 比类名）。
  点托盘就会让它们成为前台，当成「离开表」的话，菜单还没打开档位就先还回去了；
  「填成一条规则」也会永远停在 `explorer.exe`。类名表按这台机器实测的窗口定，
  表里填 `explorer.exe` 仍旧管得住资源管理器窗口（`CabinetWClass`）。
  Alt+Tab 期间 explorer.exe 还会报 `ForegroundStaging`、`XamlExplorerHostIslandWindow`、
  `ApplicationManager_DesktopShellWindow` 这几个过场窗口，而且**会夹在真窗口事件后面再报一次**；
  落在后面那一次要是当成「离开表」，刚顶上去的档位当场就被还回去，所以三个都必须在名单里。
  2026-11-21 就是靠另一个进程自己挂 `SetWinEventHook` 采了 75 秒前台事件才看清这个先后的。
- **看不见的前台窗口**（`WindowInfo.IsUnseen`：`IsWindowVisible` 为假、最小化 `IsIconic`、DWM cloaked，
  矩形整个落在虚拟屏之外/零尺寸，两条边都短于 `WindowInfo.MinTypingSide`（32）的辅助小窗，
  或者带 `WS_EX_NOACTIVATE` 的覆盖窗——用户点不到也激活不了，成了前台只可能是被程序或系统推上去的）
  单列成 `ForegroundGate.Hidden`：不组码、不出候选窗，键原样放走（语音、翻译快捷键照样生效）。
  那是换前台那一瞬间的一次采样，哪条判据判的会写进排查日志（`WindowInfo.IsUnseen(hwnd, out why)` →「看不见（最小化）」），
  敲键/单敲时还会重判一次，见下面「隐藏前台闸卡死」。
  系统会把停在屏幕外的辅助窗口点成前台——2026-12-19 本机实测：
  BkCad.App 那个 2x2、停在 -32000 的 `WS_VISIBLE` WPF 窗口在 RustDesk/Qoder 窗口最小化之后接过了前台，
  钩子于是把字母全吞掉、候选窗按「鼠标位 +24」弹到屏幕角上（鼠标停在左上角就是左上角），看着像「打不出字」。
  实测复现：把那个窗口设为前台后用不带标记的 SendInput 送 `A`，钩子回调返回吞键、候选窗出现在「鼠标 +24」夹进工作区的位置；
  ESC 后收起。前台换回可见窗口即可正常上屏。
- 同日再发一次（「输入法又跳到左上角去了」）：这次没有 2x2 窗，而是 RustDesk 的 `Tao Thread Event Target`
  （hwnd 0x20460，`rustdesk.exe`，停在 (0,0) 的 16x16 `WS_VISIBLE` 窗，exStyle `0x80800A0` =
  `WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT`）：它可见、没 cloaked、矩形也在屏内，
  旧判据把它当成真窗口。实测把前台切到它后送 `A`：钩子吞键、候选窗出现在「鼠标 +24」（鼠标在左上角即屏幕左上角）、
  上屏的 `SendInput` 落进这个 16x16 窗里哪儿都看不见。上面补的两条（小窗尺寸、`WS_EX_NOACTIVATE`）专治这类窗口；
  改后活体验证：前台切到 Tao 窗送 `A` 候选窗不再出现，切回 Qoder 在临时 TextBox 里敲 `g` 候选窗贴光标、`1` 上屏「一」正常。
  测试 +4（16x16 Tao 窗、纯 NOACTIVATE 覆盖窗、无 NOACTIVATE 的 24x24 小窗、240x24 输入条仍算打字对象），共 589。
- **别把「有没有光标」做成输入硬闸门**：2026-12-19 拿探针（Win32 走 `GetGUIThreadInfo`、UIA 走 `UiaCaret` 同一套）
  逐程序实测——WinForms 输入框两边都能探到；Win11 记事本正文、Edge 的 input/textarea/contenteditable/地址栏、
  资源管理器地址栏、重命名框（Win32 有、UIA 无）只探到一边；**Windows Terminal（TermControl 选区矩形为空）、
  cmd/conhost（同）、资源管理器搜索框（Edit 有 TextPattern 但选区矩形恒为空，输入文字后也一样）三处是真能打字的
  却两条路都探不到**；反过来 Edge 里点一段只读正文，UIA 也会在 RootWebArea 上回一个 1px 宽的假光标矩形。
  所以光标存在性只能当软信号，不能当「无光标就不启用」的硬规则；按钮/列表项/侧栏超链接上 Win32 与 UIA 都无光标，
  但 Explorer 列表项的 ValuePattern 可用（`vpAvail=True`），判输入焦点看 TextPattern 不看 ValuePattern。
  RustDesk Tao 窗焦点元素就是它自己（Pane、无 TextPattern），和没 UIA 的游戏窗在 UIA 下分不出来，
  挡它靠的还是上面的结构判据。
- **保守语义闸门**（`FocusGate` + `FocusProbe` + `FocusWatcher.OnFocus`）：结构判据挡的是「看不见的前台窗口」，
  这条补的是「看得见、但焦点根本不在收文本的控件上」——按钮、列表项、侧栏超链接。
  2026-12-19 UIA 焦点矩阵实测：WinForms 按钮、资源管理器文件列表项（`ListItem` 50007，无 TextPattern）、
  Qoder 侧栏超链接（`Hyperlink` 50005，无 TextPattern）的焦点元素控制类型明确且无 TextPattern；
  记事本正文、Edge 输入框、资源管理器地址栏的焦点元素带 TextPattern。
  `FocusGate.Verdict` 只挡说得很死的：有 TextPattern 先放行（终端这类 Text 区带 TextPattern）；没有时
  控制类型在非文本名单（Button/Calendar/CheckBox/Hyperlink/Image/ListItem/Menu/MenuItem/RadioButton/TabItem/
  Text/TreeItem/SplitButton 等）才挡；Edit/Document/ComboBox/Pane/Custom/List/DataItem/DataGrid/Window/Group
  等收文本或含糊的类型放行；问不到（`null`）是 `Unknown`，也按放行处理（见下面「非文本闸卡死」）。
  `FocusProbe` 在专用 MTA 线程上问 `Uia.FocusedElement → TextPatternOf → ControlTypeOf`
  （`Element.GetCurrentPropertyValue(30003, out VARIANT)`，槽位 8 改成返回 HRESULT），答案 `Post` 回 UI 线程
  按代数（`_foregroundSerial`）核对，过期的丢。只对规则表不管的窗口装闸（`rule is null`）：
  表里点名的程序就是用户选定的输入对象，不再用 UIA 猜。
  重问三路：前台窗口变了；`EVENT_OBJECT_FOCUS`（挂 `WINEVENT_SKIPOWNPROCESS`，只认根窗口等于当前前台的）；
  敲键时补问一次（限频 250 ms）。判 Block 时经 `EnterBlocked` 丢掉半截编码、收起候选窗并置 `ForegroundGate.NonText`，
  之后按键在组码前放走；判 Allow 回到 `ForegroundGate.Compose`。
  已知漏网（UIA 分不出，按放行处理 = 原状）：Windows Terminal、cmd/conhost、资源管理器搜索框、重命名框、游戏窗口。
  自家不抢焦点的浮层（`WindowInfo.HasNoActivate`）被系统报成前台时 `OnForegroundChanged` 直接忽略：
  活体探针里候选窗偶发被报成 `EVENT_SYSTEM_FOREGROUND`，若走「自家窗口」分支会松开闸门，
  浮层收起后不再来前台事件，闸就一直回不来了（同样不可激活的 RustDesk Tao 窗靠 `IsUnseen` 挡）。
  `FocusGateTests` 30 条，共 619。活体验证（WinForms 探针窗，TextBox/Button 交替聚焦 + 发键）：
  TextBox 出候选、Button 放键且 `KeyDown` 数数 +1、不出候选，多轮一致。
- **后台窗口的假前台事件**（2026-12-19「在 A 窗口输入，B 窗口刷新了一下，A 没失焦却打不了字，非得再点一次 A」）：
  两进程 WinEvent 探针复现——后台进程 B 里 `button.Focus()` / `listBox.Focus()`、显示/收起不带激活的浮层
  （`WS_EX_NOACTIVATE`，甚至 `vis=False`）时，系统都投了一条 `EVENT_SYSTEM_FOREGROUND`，事件 `hwnd` 是 B 或那个浮层，
  而此刻 `GetForegroundWindow()` 仍是 A（探针里 `same=False`），A 里焦点的 UIA 元素也照旧是带 TextPattern 的输入框。
  旧代码只信事件 `hwnd`：B 若是看不见的窗口或 NOACTIVATE 浮层，就落进 `ForegroundGate.Hidden` 且 `_gateArmed=false`，
  之后没有真前台事件来松闸，A 就一直不组码，直到再点 A 来一条真事件（真切换时探针里 `same=True`）。
  修法：`OnForegroundChanged` 在自家 NOACTIVATE 浮层过滤之后核一道 `hwnd != Native.GetForegroundWindow()` 直接返回；
  顺带也挡住后台事件误取消语音、误改 `_lastUserForeground` 与按程序定档的顶档/还档。
- **非文本闸卡死**（2026-12-19 晚「当前窗口能打英文字母，但怎么按 Shift 都切不回中文，去点一下右下角的托盘图标再点回来才行」）：
  `ForegroundGate.NonText` 一旦进去，只有焦点询问的回执能把它扳回 `Compose`；`OnTapKey` 在闸 != Compose 时直接 `return`，
  所以 Shift 单敲被悄悄拦掉、字母全按放行直出；点托盘让前台变成 `Shell_TrayWnd`（shell 窗口走 `OnForegroundChanged` 的同步分支置
  `Compose`），再点回来就恢复——和现象完全对得上（PassThrough 不可能：规则表里没有 Qoder；Hidden 时按键根本到不了编辑器）。
  能卡住的三个口子：① `FocusProbe` 原来只有一条 worker 线程、无超时，卡在目标进程的跨进程 UIA 调用里时后面的询问全部排队没回执
  （UIA 核心按 provider 串行，`CaretProbe` 的查询也可能一起堵）；② 旧代码 `Unknown` 回执直接 `return` 保持原判，NonText 下问不到就永远出不来；
  ③ 每次重问都 `++_foregroundSerial`，正在跑的那一单回执对不上代数被丢，得等最新那条回执。现场没留下日志（当时没有闸门日志）。
  修法：`ApplyFocusVerdict` 里 `Unknown` 与 `Allow` 一样回 `Compose`；`StartFocusProbe` 记下 `_unansweredProbeSince`（回执到了归零），
  `OnKeyDown` 在 NonText 下发现悬着的询问已超过 `FocusGate.UnansweredMs`（2000 ms）就记日志、当场按放行处理并让这一键照常组码
  （只在有询问悬着时才算超时，真在按钮上打字时每次补问都有 Block 回执，不会被误放行）；`FocusProbe` 加看门狗：一单跑超过
  `HungMs`（1500 ms）下一单另起线程接手（代号 `_generation`，旧线程回来发现代号不是自己就退出、答案不上报；同时最多 `MaxWorkers` = 3 条）；
  回执改带控件类型/是否 TextPattern/耗时（`FocusAnswer`），日志才写得出依据。
  新增输入排查日志 `InputLog`：`%APPDATA%\BobIme\input-yyyy-MM-dd.log`（和语音/翻译日志一样按天、256 KB 轮转、留 7 天，启动时也记版本行）：
  前台换成（窗口描述 + 规则/闸，判成看不见时括号里带判据原因）、被忽略的前台事件（自家浮层 / 假前台，节流 3 s）、焦点判定（判定 + 依据 + 耗时 + 代数，闸变必记、否则 3 s 节流）、
  单敲切档（切到哪档 / 被哪一档闸拦）、隐藏前台重判（先前判成看不见的前台已恢复可见）、非文本闸超时放行、探针换线程；不记敲的字、不含任何 Key。
  单测 `FocusProbeTests` 5 条（答案带耗时、异常算 Unknown 且线程续用、顶替排队、卡住换线程且旧答案不上报、线程数封顶）
  + `FocusGateTests.PendingExpired` 2 条，共 651。活体（debug 构建 + 冒烟窗 `FgSmoke.exe` TextBox）：前台切成 FgSmoke → 判定放行
  （带 TextPattern，0 ms）→ 单敲切档 → 英文，打 `abc` 原样进框 → 单敲切档 → 中文，`g` 被吞、框里仍 `abc`（候选窗被系统报成前台，
  日志记了「忽略前台事件：自家不抢焦点的浮层」）→ `1` 上屏「一」，框里 `abc一`；关窗后前台回 Qoder，日志逐条对得上。
- **隐藏前台闸卡死**（2026-12-19 深夜「切换回 Qoder 的界面，输入框只能打英文字，无论怎么按 Shift 都没用」）：
  `input-2026-12-19.log` 第 625–635 行留下全程：22:47:49 前台还在 `rustdesk.exe`，22:47:52.033 变成
  `explorer.exe Shell_TrayWnd`（点了任务栏按钮），84 ms 后 22:47:52.117 前台换成 Qoder CN（hwnd 0x19D07EA）
  却被判「看不见，闸=隐藏前台」；之后 22:47:57–23:07:02 八次单敲 Shift 全记「单敲切档被拦：闸=隐藏前台」，
  字母走 Hidden 分支 `return false` 原样放走——和反馈的「只能打英文、Shift 没用」逐字对上。23:09:56 一次前台变化
  （探针窗口一闪）把 Qoder 重判成「语义闸门装，闸=组码」才恢复；23:48 探针看那个窗口本身完全正常
  （可见、没最小化、没 cloaked、矩形 (2799,39)-(4507,1177)、无 NOACTIVATE），说明 `IsUnseen` 判真的是换前台那一瞬的
  旧状态（从任务栏恢复/动画里最小化还没退干净、窗口还没摆出来之类；当时日志只写「看不见」，分不出是哪一个）。
  Hidden 和 NonText 一样「进去后只有下一次前台事件/回执才能出来」：`OnKeyDown` 的 Hidden 分支不补问、`OnTapKey` 直接拦、
  `_gateArmed=false` 连焦点事件也不听，用户一直待在这个窗口里就永远卡着。修法：
  ① 日志写明判据原因——`WindowInfo.IsUnseen(hwnd, out why)` / `UnseenWhy(...)` 给出 不可见/最小化/被 DWM 隐藏/尺寸/在屏幕外/过小/NOACTIVATE，
  日志行变成「看不见（最小化），闸=隐藏前台」；② 敲键、单敲时在 Hidden 分支先 `TryRecoverHiddenGate()`：
  拿此刻 `GetForegroundWindow()` 再判一次 `IsUnseen`，已经看得见就记「隐藏前台重判：… 已经看得见」并按它重走一遍换前台
  （`OnForegroundChanged` 的正文拆成 `ApplyForeground` 供两处共用，语音取消留在事件入口），这一键照常组码/切档，
  不必切窗口才恢复；真看不见（2x2 辅窗、Tao 窗）就照旧放行。单测新增 `UnseenWhy_NamesTheCriterionThatHidTheWindow`，**691 测试通过**。
  ③ 另记：查日志时（23:48）这台机器前台是 `LockApp.exe`（23:24:53 起，锁屏），此桌面无输入 40+ 分钟，
  23:46:35 那条 `testhost.exe` 假前台事件是跑单测留下的；解锁后再犯，新日志会直接写出看不见的原因。
- 开机时已经在前台的那个窗口不等事件，构造函数里自己补一次 `OnForegroundChanged`。
- 表为空等于没这个功能；`FocusWatcher` 装不上也只是规则表不生效，输入法本身照常用。

## 词序调整

同一个码里谁先出，词库给的是默认答案：五笔按 TSV 行序（`QueryByBand` 的 `ThenBy(Index)`），
拼音先出码正好敲满的那一组、其余按第三列词频；
这一层之上还压着整列的四段序：常用单字 → 词组 → 生僻单字 → 图标（见上面「混输规则」）。
想改某一码的先后不必动词库文件——设置里那两块规则表（五笔、拼音各一块）按编码改写自己那一侧的次序。

- 规则模型是 `BobIme.Core.WordOrder`：`Code` + `Words`，短记号 `qqqq:金,狗狗`。
  编码一律转小写、只认 a–z，词表去掉空项和重复项，上限 32 条、每条 30 个词，都收在 `Parse` / `Normalize` 里。
  `CodeKey` 是给「用户填进来的编码」做同一套清洗的入口，界面和 `Peek` 都靠它，不认的输入直接当空。
- 存进 `settings.json` 的 `wordOrders`（五笔）和 `pinyinWordOrders`（拼音），走 `AppSettings` 里的 `WordOrderJsonConverter`（写 `Token`、读 `Parse`），
  和 `windowRules` 一个套路子：老配置文件缺这两个键就是空表，不需要迁移；手写成 `QQQQ:狗,金` 这种也读得进来，
  畸形条目丢掉，不会因为一行坏数据把整份设置打回默认。两套各自 `Normalize`，各自 32 条上限。
- 生效点在 `CodeTable.Query` 的最后一步：查完过一遍 `WordOrder.Apply(候选, 本侧规则, 这次查的编码, 本侧来源)`，分两种走法。
  **编码正好敲满某条规则**（`MoveBlockToFront`）：这个编码的词整组挪到最前，组内先按登记的次序，登记外的靠 LINQ
  稳定排序接在登记的后面。整列常用字先出之后，这一条还是想把某个词放到常用字前面的唯一出路：拼音 `gui` 用它把「贵」提到「鬼」之前，
  五笔 `qqqq` 用它把「狗狗」放回「金」之前。
  **编码还没敲满**（`RankWithinSeats`）：只把编码完全等于规则编码的那些候选拿出来，在它们原本占的席位里重排，席位不动，
  所以五笔的「简码先出」（按码长分带）、拼音的「敲满先出、其余按词频」和「常用字先出、生僻字垫底、图标最后」这几条照旧。分成两种是故意的：前缀式的置顶会把 `k` 的简码
  席位和 `khlg` 的席位搅在一起，谁也说不清结果。
- 混输时两张表各查各的，`ImeEngine.Query` 把两串合成一页流之后，`OrderAcrossSources` 再对合并结果各走一次 `Apply`：
  每次只认自己那一侧来的候选（`Source` 相同、编码相同才动），所以拼音置顶的词才会排到五笔那一串前面，五笔的规则也碰不到拼音的候选。
  没挂规则时这一步整个跳过，合流的配额照旧。
- 规则按来源两套并行：`ImeEngine.WubiWordOrders` 只下发给五笔码表，`PinyinWordOrders` 只下发给拼音码表，
  `ImeController` 透传，`Program.ApplySettings` 保存后两边各推一次，所以改完不用重启，词库文件也不动。
  `ImeEngine.Peek(code, source)` 是给设置界面用的只读查询，不碰组码缓冲，也只查 `source` 那一侧的码表和码长上限，
  所以五笔那一栏列不出拼音的长码，反过也一样。
- 每一块只列本侧码表里**精确等于所填编码**的候选（前缀命中的其它码长不列），截到 30 条，跟规则能存的下限一致。
  预览把界面上正在改的这份草稿规则套在 `Peek(code, source)` 的结果上再显示，所以点「清除规则」能立刻看到词库原本的次序，
  「取消」也不会把没保存的次序留在引擎里。列表空了才删掉这条规则：现在只登记一个词也管用，那条规则就是把这个词置顶。
- 规则按编码和来源生效：同一个编码在五笔和拼音各归各的规则，改一边不动另一边。它不造词，词库里没有这个词就占不到候选位。
  要加词只能改 `data/dict` 那两份 TSV，改完重启（词库只在启动时读一次）。

## 标点档

菜单上半组二选一：英文标点 / 中文标点，状态就是 `ImeController.ChinesePunctuation`。

- 中文标点档把标点键换成全角自己送出去，所以这个键要被吞掉；英文标点档一个都不碰，
  半角全角由目标程序自己决定。英文模式在两道闸门之前，标点档自然不生效。
- 对照表在 `Punctuator`。未按 Shift：`, → ，`、`. → 。`、`; → ；`、`` ` → · ``、`\ → 、`。
- 按住 Shift：`< → 《`、`> → 》`、`? → ？`、`: → ：`、`~ → ～`、`| → ｜`、`_ → ——`、
  `1 → ！`、`6 → ……`、`8 → ×`、`9 → （`、`0 → ）`。
- 只按 Shift 才算标点，Ctrl/Alt 组合仍旧先放行、编码不动；表里没有的键（`@` `#` `%`、大写字母）照旧漏过去。

## 符号面板

托盘菜单最上面「符号输入」，点开 `SymbolForm`：按设置里的「出现位置」摆在屏幕正中（工作区居中）或贴着光标，
是一块分组格子，点一下就把符号送进正在打字的程序。分组在 `Symbols`，画和点都在 `SymbolForm`，格子按 16 列排、
不滚动也不分页；高度按各组里最多的行数一次定死，换分组不动窗口尺寸，面板也就不会跟着挪。第一组「工程」是机械制图常用
符号：直径 `⌀`、角度和素数 `°′″`、形位公差 `⏤▱○◎⊙⊕`、沉孔锪孔 `⌴⌵`、`㎜㎛㎫` 这类单位。

- 面板不激活，所以点它不会把前台抢走，`SendInput` 的字仍旧落在他的光标上（见「不抢焦点的浮层」）。
- 点格子只上屏、不关面板，连着点几个就出几个；× 关闭，标题栏可以拖，但重新打开仍旧回到设置里那个位置。
- 打开面板前会先把候选窗收起来，免得两层浮窗叠在一起。
- 引号 `0xDE` 一个键位要出一开一合，`Punctuator` 里记一个 `_quoteOpen` 轮流，单双引号共用这一次翻转。
- 方括号不在表里：`[` `]` 是翻页键，中文标点档也不能把它们抢去当【】；`Shift+[`（也就是 `{`）
  既不在表里也不翻页，照旧放行。
- 编码没挑完时先上屏第一候选再接标点，两段拼成一次 `SendInput`，中间不会插进别的字。
- 标点档只管换键，不碰总开关，也不清当前编码——点了标点档接着打刚才那串码还是原来的候选。

## 大写英文

大写字母一律不当编码，原样交给目标程序：

- 按住 Shift 敲的字母由钩子里自己记录的修饰键状态判定，直接放行。
- Caps Lock 开着敲出来的也是大写，同样放行。这个状态每次按键现读
  `GetKeyState(VK_CAPITAL)`，不自己维护影子状态，切灯之后立刻生效。
- 放行时不清编码缓冲，所以不会把他还没挑完的词顺手顶上屏；
  而按下 Caps Lock 那一下属于未指派按键，会先把当前首选词上屏，
  于是「中CPU」这类混排的顺序是自然的。

## 中/英切换

默认单敲左 Shift 切中/英（这个键在设置里能换），和系统输入法的手感一致：

- 「单敲」的判定在钩子里记账：左 Shift 按下后，抬起之前只要碰过任何一个别的键就不算，
  于是 Shift 打大写字母、Ctrl+Shift 切布局都不会误触。判定只看被绑成单敲的那一侧抬起，
  另一侧（默认右 Shift）单敲不切。
- 记账和回调都跑在钩子回调里，所以切模式这件事是 `Post` 回消息循环做的，回调本身只投递。
- 英文模式一个键都不吃，全交回目标程序；「启用/停用」热键的判断抢在这道闸门前面，
  否则关掉中文之后就没法再把它开回来。
- 中英切换键切到英文时，手上还没组的编码默认原样上屏（打了一半的 `qqw` 就送出 `qqw`），
  由 `AppSettings.EnglishToggleCommitsCode` 把关，取消勾选就是丢掉。两条快捷键路径都走 `ImeController.FlushCode()`：
  单敲那条在 `ToggleChineseMode()` 里，组合键那条在 `OnKeyDown` 里，组合键仍旧吃掉按键。
- 托盘菜单和「按程序定档」走的是 `SetChineseMode`，不送：窗口刚换人时往新焦点里塞几个字母是错的，
  那半截编码直接丢，不然切回来它还在，上屏时机就乱。
- 托盘菜单的「英文输入」和中文三档走的是同一个 `SetChineseMode`，所以键盘切完菜单亮英文、
  菜单点回中文档，两边不会各记一套状态。
- 托盘图标跟着换：中文是蓝底「五」(`app.ico`)，英文是琥珀底「A」(`app-en.ico`)，
  停用和英文是两回事：停用时显示 `app.ico` 去色后的灰色「五」（`Grayscale` 启动时按 `SM_CXSMICON` 现算一份，
  不另存图标文件），提示文字同时标「（已停用）」；「启用输入法」菜单项也不打勾。

## 设置

托盘菜单「设置…」开 `SettingsForm`，配置模型和读写都在 `AppSettings`，文件是 `%APPDATA%\BobIme\settings.json`。

- 界面拿到的是 `Clone()` 出来的副本：「保存」才回写并落盘，「取消」或直接关窗口就丢掉；
  「恢复默认」只是把控件填成 `new AppSettings()`，还得再点一次保存。
- 界面分九页（`TabControl`：常规 / 候选 / 词序 / 按程序定档 / 语音 / 翻译 / 帮助 / 说明 / 关于）。`BeginPage(标题)` 开一页、挂一个
  `TabPage` 并换上一张新的两列表 `_outer`；`BeginBlock(折行宽度, 标题)` 开一块（块内仍旧是左标签、右控件两列），
  `Flush()` 把攒下的块并排摆成一行，只攒了一块就跨两列。各页并排的是常规页的「启动档位 | 快捷键」「符号面板 | 配置文件」、
  语音页的「语音输入 | 豆包语音识别」和翻译页第一行的「翻译 | 翻译引擎」、第二行的「豆包翻译 | 微软翻译（Azure）」、第三行的「讯飞机器翻译（新） | 必应网页翻译（免 Key）」；候选、词序、按程序定档三页的块各占一整行。
  「保存 / 取消 / 恢复默认」排在页签外面下方的 `root` 里，不跟着页面滚。说明文字按所在那一档折行宽度封顶
  （`BlockNoteWrap` 560 / `WideNoteWrap` 1160），窗口宽度由宽的那几块管着，不会跟着最长的一句往宽里撑。
  构造末尾对每页各量一次 `PreferredSize`，宽高取最大那页再加 `PageSlack`（12 像素：实际排版比量出来的会多几像素，
  贴着边会冒出一条没用的滚动条）；`TabControl` 边框和页签条吃掉多少宽高靠一次临时尺寸量差值，所有页同一个尺寸，
  切页时窗口不跳。装不进工作区就夹住页签区高度、让 `TabPage.AutoScroll` 自己滚。
  最后三页「帮助」「说明」「关于」不走 `BeginPage`：`InfoTab(标题, 控件)` 把 `InfoPages.NewBox(_bodyFont)`（铺满页签的只读 `RichTextBox`）
  挂进 `TabPage`，`InfoPages.Fill(...)` 排版；它们不进 `_pageGrids`，窗口大小仍由前六页定。「帮助」页的正文是 `docs/translate-credentials.md`，
  经 `BobIme.Shell.csproj` 的 `<EmbeddedResource LogicalName="BobIme.Shell.TranslateCredentials.md">` 内嵌进程序集，`InfoPages.HelpDocument()` 读出、
  `InfoPages.FillHelp(...)` 按受限 Markdown 排版（`#`/`##` 蓝字加粗、`###` 墨色加粗、`- ` 项目符号、`1. ` 编号步骤挂起缩进、空行保留、
  正文里的 http(s) 网址蓝字下划线可点，命中测试与 `Fill` 共用 `AttachLinks`），网址回调是 `OnHelpLink`（`UpdateFlow.OpenInBrowser`），
  「关于」页的链接回调是 `OnAboutLink`。说明和关于原来是托盘菜单里的「说明」「关于」两个独立窗口（`TextDialog`），现在托盘只剩「设置…」「退出」。
- 导出走 `Save(path)`，写的是 `ReadDraft()`，也就是界面上这一份，没点保存的改动一起带走；
  导入走 `TryLoadFrom(path)`，值先 `WriteControls` 铺到控件上，仍要点「保存」才落盘。
  读文件有两条路，别混：`Load` 是给常驻进程兜底的，坏文件静默回默认值；
  `TryLoadFrom` 给导入用，读不到、JSON 坏了、或者压根不是这份配置都返回 false，界面才说得出「这个文件不对」。
  认身份靠文本里出现几个只有我们才写的属性名之一（`startupMode`、`windowRules`……），
  因为随便一份 json 都能反序列化成「全是默认值的那一份」；手改的精简文件只留几项也算过。
- 启动输入档和启动标点档只在 `Program` 起 `ApplyStartupMode` 时读一次，改了要重启才见效；
  其余几项保存后当场接上——`ImeController.Settings` 整个换掉，下一次按键就走新键位。
  「切换为英文时，原中文编码直接上屏」摆在「启动档位」这块里，属于当场生效那一边：控制器每次按键现读 `Settings`。
- 设置窗口开着期间 `LowLevelKeyboardHook.CaptureOwner` 填成那个对话框的句柄，钩子照挂，但只有它确实是
  前台窗口时才一律放行。不这么做的话，录入框要接的那个键会先被钩子吃掉，切中英、切标点档顺手就触发了。
- 键位是 `KeyBinding`（VK + Ctrl/Alt/Shift + 是不是单敲），存成 `ctrl+.`、`tap:lshift` 这种 token。
  组合键、单敲、以及语音触发键才用的裸单键（`k`、`f1`）三种形态；`TryParse` 单段 token 就当裸键，
  `IsModifierKey` 仍拦住「只写一个修饰键」的 token。单敲只认左右 Ctrl/Alt/Shift 这六个 VK，跟钩子里那套判定共用
  `KeyBinding.IsModifierKey` / `KeyBinding.FromKeyData`，录入框和实际按键行为不会各记一套规则。
  WinForms 的 `KeyDown`/`KeyUp` 碰上修饰键只报通用的 VK_SHIFT/VK_CONTROL/VK_MENU（0x10/0x11/0x12），分不出左右
  ——之前直接拿它拼组合，单按 Alt 会记成「Alt + Alt」。现在 `KeyBox.WndProc` 先看原始消息：
  `KeyBinding.ModifierVkOf(vk, lParam)` 按扫描码 0x36 认右 Shift、按扩展位（lParam bit 24）认右 Ctrl / 右 Alt，
  解出 0xA0–0xA5 再走单敲判定（「右 Alt 单敲」→ `tap:ralt`）；`FromKeyData` / `TryParse` 都不收通用的 0x10/0x11/0x12。
  录入框里还没抬起又按了第二个修饰键就作废单敲，连发不算新的一下，和钩子 `TrackTap` 的口径一致。
  `SettingsForm.KeyBox` 只有语音触发键那个框传 `anyKey: true` 才收裸键，其余三个录入框还是要求带修饰键或单敲。
- 两个功能绑到同一个键时 `FindToggleConflict()` 拦下保存：中英切换、标点切换、停用热键和启用中的语音触发键、启用中的翻译两个快捷键（截图翻译、翻译窗口）撞车，一个键就同时做两件事。
  语音或翻译没启用时它名下的键不参与查重。
- 「语音」页的「语音输入」「豆包语音识别」两块：开关、触发键、触发方式（按住 / 按一下）、出字方式（整句 / 边说边出）、语义顺滑、「麦克风」行的测试麦克风、API Key、资源 ID。
  「启用语音输入」受 `VoiceAvailability.BlockReason(hasMicrophone, apiKey)` 管：本机没有麦克风（`MicrophoneCapture.HasDevice` = `waveInGetNumDevs() > 0`）或 API Key 空着，
  `RefreshVoiceGate` 就把勾去掉、勾选框置灰，下面 `_voiceGateHint` 红字写明缺什么（两种都缺时两句并一句）；`_voiceApiKey.TextChanged` 边填边判，填上马上能勾。
  构造末尾先把 `_voiceApiKey.Text` / `_translateApiKey.Text` 和微软、讯飞的五个凭据框填上再 `WriteControls`（`WriteControls` 末尾也调 `RefreshVoiceGate`、`RefreshTranslateGate`），
  免得先铺勾选状态时 Key 还没进框、被误判成没填。保存时不再单查语音 Key（勾不上就带不出 true）；翻译那边仍是在保存时拦。
  凭据框不归 `WriteControls` 管：构造末尾单独填一次，「恢复默认」「导入配置」都不动它；
  点「保存」后由 `Program` 比较新旧值，变了才写各自的凭据文件（`VoiceCredential` `voice-key.txt`、`TranslateCredential` `translate-key.txt`、`MicrosoftTranslateCredential` `translate-ms.txt`、`XfyunTranslateCredential` `translate-xfyun.txt`，都在 `%APPDATA%\BobIme\`），
  写失败弹框说明本次改动只在当前运行里有效。这些字段都不在 `AppSettings` 里，所以导出配置和安装包都带不走它们。
- 「翻译」页第一行「翻译 | 翻译引擎」、第二行「豆包翻译 | 微软翻译（Azure）」、第三行「讯飞机器翻译（新） | 必应网页翻译（免 Key）」：
  「翻译」块：开关、截图翻译快捷键、翻译窗口快捷键（两个都是 `KeyBox(anyKey: false)`，只收带修饰键的组合）、翻译语言下拉（`LangOption`：`auto` 加 32 种语言）、最小字号；
  「翻译引擎」块：引擎下拉（`_translateEngine`，`Option` 的值为 `SettingsForm` 私有枚举 `TranslateChoice { Bing, Microsoft, Xfyun, Doubao }`，四项依次为「必应网页翻译（免 Key）」「微软翻译（Azure）」「讯飞机器翻译（新）」「豆包（火山方舟）」）和说明；配置里的 `TranslateEngine` + `TranslateTextProvider` 由 `ChoiceOf(settings)` 折成这一项、由 `ReadDraft` 写回（豆包→`Doubao` 引擎且不动原选中 provider；其余→`LocalOcr` + 对应 provider），所以 settings.json 里数字的含义和默认值都不变（豆包仍是默认，显示在下拉第 4 项）；原来的独立「文本翻译」下拉已去掉；
  「豆包翻译」块：火山方舟 API Key；「微软翻译（Azure）」块：微软 Key / 区域；「讯飞机器翻译（新）」块：讯飞 APPID / APIKey / APISecret；「必应网页翻译（免 Key）」块：没有输入框，只有一条说明（不用凭据）；
  `RefreshTranslateGate()` 按选中的 `TranslateChoice` 把用不到的框置灰（豆包只开豆包 Key；微软只开微软两框；讯飞只开讯飞三框；必应全灰），引擎下拉的 `SelectedIndexChanged` 接上它；
  `MicrosoftTranslate` / `XfyunTranslate` 属性返回清理（trim）后的新凭据记录，和旧值相等就不写文件。
  保存前在 `draft.TranslateEnabled` 下按所选路线查缺什么：豆包缺 Key 仍提示「还没填豆包翻译（火山方舟）的 API Key」；微软缺 Key / 区域分别提示；讯飞缺 APPID / APIKey / APISecret 分别提示；必应网页翻译不查凭据；
  讯飞且指定了它不支持的目标语言（`XfyunTranslateClient.MapLanguage(draft.TranslateTarget) is null`，32 种里只支持 25 种）提示改用必应网页翻译或微软翻译、或在「翻译语言」里换一种；都走 `WarnTranslate` 拦下、切到 `_translatePage` 并把焦点放到缺的那一格。
  四种凭证文件的落盘和日志追加抽成了共用件 `CredentialFile` / `FileLog`，`VoiceCredential` / `VoiceLog` 与 `TranslateCredential` / `TranslateLog` 只是各给各的文件名；输入闸门的 `InputLog`（`input-yyyy-MM-dd.log`）同样走 `FileLog.AppendDated`。
- 「测试麦克风」（`Speech/MicrophoneTest.cs`）：语音页「麦克风」行的按钮，点一下开麦录 `DurationMilliseconds`（3 秒），
  期间按钮置灰、50 ms 的 `Timer` 拿 `MicrophoneTest.Level` 刷旁边的 `MicMeter` 电平条（0–1，空槽到满格，音量口径同 `VoiceLevel`），
  到点自动 `Finish()`。`Record` 在抓音线程里锁着累计块数、字节数、峰值和平均电平；`Judge` 只看三样：
  一块都没收到 → 没收到声音数据；峰值 ≤ 0（≤ −50 dBFS）→ 没有听到声音；峰值 < `QuietLevel`（0.25，即 −40 dBFS）→ 听到的声音很小；
  其余 → 听到了声音，并报峰值 dBFS。结果文字有问题标红、正常标绿；不联网、不需要 API Key，也不看「启用语音输入」勾没勾。
  打不开的 `MicrophoneException` 原样显示（文案同语音输入）。`Dispose` 里停 Timer 并把还在录的麦克风收掉，录音中关窗口不会漏线程。
  日志：`麦克风测试：开始` / `麦克风测试：{结论}（录音 ms、块数、字节、音量峰值与平均 dBFS）` / `麦克风测试：打不开：{原因}`。
- 翻页键四组可选（`PageKeySet`：`[ ]`、`- =`、`PgUp/PgDn`、`← →`），`Prev()` / `Next()` 给出 VK，
  控制器按键比对；符号面板位置（`PanelPlacement`）决定 `SymbolForm.ShowAt` 走 `Center` 还是 `Locate`；
  托盘双击开面板由 `TrayDoubleClickOpensSymbols` 把关，默认关。
- 每页候选数落在 `ImeEngine.PageSize`（夹 1–9，改档位时当前页夹回可用范围），控制器只是转一手；
  设置界面按 3–9 给，因为选词靠 1–9 数字键。
- 「候选窗位置」三档（`CandidatePlacement`：跟随输入光标 / 跟随鼠标 / 桌面右下角）存进设置，
  保存后交给 `CandidateForm.Placement`；翻页不重新定位，所以改了要等起下一段编码才看得出效果。
  给 `CandidateForm` 这类 Form 派生类新增 public 属性要加
  `[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]`，否则 WinForms 源生成器报
  **error WFO1000**，构建直接失败。
- 「按程序定档」是一张表格（程序名、档位下拉、整窗放行勾选）：「添加一行」插入空白行，
  「填成一条规则」取打开设置之前那个前台程序的文件名（读不到就置灰），删行走「删除一行」按钮
  （跟着 `CurrentRow` 走，点按钮时焦点已经离开表格也不要紧），选中一行按 Del 是同一件事。
  勾选整窗放行后，同一行的档位格置为只读并改灰字，避免出现自相矛盾的组合。
  勾选格走 `CurrentCellDirtyStateChanged` 当场提交，值才立刻落到行上；程序化填表不触发
  `CellValueChanged`，因此 `AppendRule` 与 `WriteRules` 各自补刷一次灰度。
  换档的判定见「按程序定档」。表读回的是 `Clone()` 里另起的列表，界面里删一条不会当场改掉正在生效的那份。
- 「五笔词序」「拼音词序」两块各是一个 `WordOrderPanel`：规则一览（编码 + 词序两列，只读）、「编码」录入框、
  候选次序列表（上移 / 下移 / 清除规则）。两块只差一个 `CandidateSource`，各查各的码表、各存各的规则；
  编码框改动重列候选，选一览里的一行把它的编码填进框里。草稿分别攒在两个面板里，
  「保存」由 `ReadDraft` 带回 `WordOrders` 和 `PinyinWordOrders`，判定和生效见「词序调整」。
  一览与「编码 / 次序」并排放是为了少长一屏高；两块在「词序」页里上下叠着、各占一整行，
  这一页也是设置页里最高的那一页，窗口高度由它定。没有拼音词库时拼音那一块整块置灰。
- 读文件容错到底：缺文件、坏 JSON、枚举写了不认得的值，一律回默认，`Normalized()` 再夹一遍范围。
  配置文件被手改坏了也只是回到默认档，不会启动失败。

## 候选窗定位

候选窗摆在哪儿由设置里的「候选窗位置」定，三选一：跟随输入光标（默认）、跟随鼠标、桌面右下角。
`CaretLocator.Locate(size, self, placement, onLateCaret)` 按档位取锚点，之后一律夹进工作区、再让开置顶窗口。

- 跟随输入光标按四级找位置：系统光标 → UIA 光标 → 鼠标 → 工作区左下。
  系统光标取前台窗口线程的 `GetGUIThreadInfo`；编辑控件挂在另一个线程时，跟着 `hwndFocus` 所属线程再查一次。
  浏览器、Electron 这类程序不建系统光标，第二条路去问 UIA（`UiaCaret`）：焦点元素的 TextPattern 选区
  折叠成光标时给的是 `left/top/width/height` 四元组，取最后一块的左下角，和系统光标同一档物理坐标。
  矩形要落在前台窗口矩形里才算数，否则当脏值丢掉——宁可退回鼠标位，也别把候选窗甩出屏幕。
- **UIA 那一步不跑在 UI 线程上（`CaretProbe`）**：跨进程 COM 调用碰上目标程序忙能卡上几秒，
  而低级键盘钩子的回调也在这条 UI 线程上，回调超过 `LowLevelHooksTimeout` 系统会静默摘掉钩子
  （注册表没设该值时 Win10 1709+ 默认 1 秒，更老的系统更短），所以 `CaretLocator` 的 `UiaProbe`
  （包着 `UiaCaret.TryCaret` 的静态 `CaretProbe`）用一条专用 MTA 后台线程问 UIA
  （`Uia` 缓存的 `CUIAutomation` 实例只在它上面创建、只被它用），UI 线程最多等 `UiaWaitMs`（80 ms）：
  等到了直接用；等不到先用鼠标位兜底，查询晚点回来再从后台线程回调 `onLateCaret`
  （`CandidateForm.LocateRelocated` / `SymbolForm.ShowAt` 记序号认领，转回 UI 线程、
  按当前窗口尺寸走 `CaretLocator.LocateFromCaret` 把窗口挪过去；中途起了新编码或换了前台就作废）。
  没开工的旧查询被新查询顶掉；正在跑的那一个卡着时，后面的查询排着等它回来、各自超时走兜底。
- 跟随鼠标就是 `GetCursorPos` 往下让 24 像素，不看光标；鼠标停在屏幕边上时照样夹进工作区。
- 桌面右下角取工作区右下角减窗口尺寸再留 8 像素，落在任务栏上方，位置跟编码长短无关。
- 三条路都取不到才跟着鼠标。所以「候选窗跑到鼠标那儿」通常意味着这个程序既不建系统光标、
  焦点元素也没实现 TextPattern，不是取错了位置。前台窗口本身看不见时根本不会走到定位，见「按程序定档」。
- 设置界面开着时钩子按前台窗口放行（`LowLevelKeyboardHook.CaptureOwner`）。判据不用「对话框开着没」：
  模态框挡不住 Alt+Tab，切到别的程序还照抄放行，就会顺手把那边的输入档、标点档改掉。

- 夹完还要看该点上压着谁：`WindowFromPoint` 拿到窗口、`GetAncestor(GA_ROOT)` 回到根窗口，
  只有它带 `WS_EX_TOPMOST` 且不是我们自己时才算被挡。普通程序不置顶，压不过候选窗，
  所以只有开始菜单这类 shell 窗口会触发。
- 被挡就往边上挪：左、右、下、上取第一个放得下的，最多挪 4 次。
  开始菜单卡片居中，所以实际总是落到左边空白；全屏置顶窗口四边都放不下，就留在原位。
- 这一步不能用「命中的是不是前台窗口」判断：开始菜单的前台窗口本身就是要躲的东西。

## 不抢焦点的浮层

候选窗和符号面板都是 `FloatingForm`：无边框、置顶、不进任务栏、不激活。

- `ShowWithoutActivation` 只挡 `Show()` 那一下，`WS_EX_NOACTIVATE` 只挡标题栏和任务栏那一路；
  客户区的点击要自己回 `WM_MOUSEACTIVATE = MA_NOACTIVATE`，否则点一下箭头就把前台抢走，
  之后的 `SendInput` 全落进自己窗口里，字就没了。这两条都在基类里，别在子类各写一遍。
- 符号面板因此只用鼠标：分组标签换类、格子直接上屏、× 关闭，标题栏可以拖着走。
  它不接收键盘，键盘仍旧归正在打的那个程序，输入法钩子照常工作。
- 语音浮层（`VoiceOverlayForm`）也是同一个基类：不进任务栏、不抢焦点，摆在当前屏幕工作区中线略偏下，只画不点。

## 语音输入

2026-12-17 接入豆包（火山引擎）流式语音识别 2.0。默认关闭：`VoiceEnabled` 关着时钩子不吞任何键、不联网、不碰麦克风。
2026-12-19 晚起，没有麦克风或没填 API Key 时不能启用：`Speech/VoiceAvailability.cs`（`public`，可单测）的
`BlockReason(hasMicrophone, apiKey)` 给出缺的那几样（空串表示可以启用），`CanEnable` 就是它为空；
设置里复选框与托盘「启用语音输入」都按这一条置灰——托盘在 `SyncStatus` 和菜单 `Opening` 时重判（`RefreshVoiceGate`），
挡着时把已经打开的 `VoiceEnabled` 收回、调 `_voice.Configure` 并写回配置，插上麦克风或重新填好 Key 后恢复可选；
`VoiceInputManager.Configure` 里 `_enabled = VoiceEnabled && CanEnable(MicrophoneCapture.HasDevice, _apiKey)` 再兜一道，
配置里带着 true 也不算启用（触发键不接管、`BeginSession` 里原来那段没 Key 弹浮层提示成了死代码，已删）。
`MicrophoneCapture.HasDevice` = `waveInGetNumDevs() > 0`。
触发键、触发方式、出字方式、语义顺滑全由用户在设置里自己定（`AppSettings`）：
`VoiceTrigger`（`KeyBinding`，任意单键或组合键、单敲修饰键也行，默认单敲左 Ctrl）、
`VoiceTriggerMode`（`Hold` 按住说话 / `Toggle` 按一下开始，默认 Hold）、
`VoiceOutputMode`（`Whole` 说完整句出字 / `Live` 边说边出字，默认 Whole）、
`VoiceSmooth`（请求里的 `enable_ddc`）、`VoiceResourceId`（默认 `volc.seedasr.sauc.duration`）。

- **钩子**：`LowLevelKeyboardHook` 多了 `OnKeyUp`（先清 `_downModifiers`、再回调、再查 `_swallowed` 决定吞不吞），
  抬起要通知到「按住说话」，所以 keyup 在吞掉的分支之前回调。`Program.OnKeyDown` 在整窗放行判断之后、给 `ImeController` 之前问
  `_voice.OnKeyDown(key)`，返回 true 这个 keydown 就到此为止；`OnKeyUp` 无条件转给 `_voice.OnKeyUp`。
- **状态机** `Speech/VoiceHotkey.cs`（纯逻辑；钩子线程喂事件，界面线程 `Cancel`/`Configure` 复位，内部一把 `_gate` 锁）：
  - 单敲修饰键（`IsTap`）Hold 档：keydown 放行 Ctrl/Shift（`IsHarmlessModifier`）、吞掉 Alt（会去激活菜单栏），开始录音；
    期间敲别的键 → `Cancel` 且那个键放行（修饰键照常拼成 Ctrl+C）；触发键自动连发不算新的一下，
    吞不吞跟这次按下走（`_swallowTap`）：Alt 按下被吞了，连发也跟着吞——只放连发、抬起又被钩子吞掉，
    目标程序就只见按下不见抬起，Alt 会一直卡着（浏览器里点链接变 Alt+点击下载）；Ctrl/Shift 按下放行，连发也放行；keyup 输出 `Stop`。
    Toggle 档：按下记 `_armed`、keyup 才切换开停（按住不放的连发不算新的一下）。
  - 裸键/组合键：Hold 档 keydown 吞掉并 `Start`，连发吞掉（`Holding` 期间同 vk 返回 `(true, None)`）；敲别的键 `Cancel` 放行；keyup `Stop`。
    Toggle 档每按一下切换，用 `_repeatVk` 认出连发。
  - 录音途中（`Holding`/`Active`）按 Esc → `Cancel` 并吞掉，除非触发键本身就是 Esc。
  - 取消/超时后 `_ignoreUntilUp` 记住还按着的触发键：连发吃掉（非 tap，或按下被吞的 tap 如 Alt）或放行（按下放行的 tap 如 Ctrl/Shift），
    直到 keyup 清零，免得下一次连发又开一段，也保证被吞的按下和抬起成对（`_swallowTap` 保留到 keyup）。
  - `Abort()`（切前台、打开设置、停用、退出、到点自动收尾）复位但记住 `_ignoreUntilUp`，按一下开始档里按下还没抬起就被打断的那半下也作废（`_armed = false`）；`Reset()`（设置改了）清零全部。
- **调度** `Speech/VoiceInputManager.cs`：钩子线程只调 `VoiceHotkey` 并把动作 `_post` 回界面线程（`Program.Post` 走 `BeginInvoke`）；
  开麦、连豆包、上屏全在界面线程。`Configure(settings, apiKey)` 在启动和每次保存设置后调用；关掉开关就 `CancelSession`。
  一次说话是一个 `Session`：构造时快照 ApiKey/ResourceId/模式/请求 JSON，带 `Cts`、`StopSignal`(TCS)、`Mic` 和音频通道。
  `CancelSession` 先把 `_session` 置空再取消，紧接着的新一段不用等旧会话收尾。
- **采集** `Speech/MicrophoneCapture.cs`：winmm `waveIn*` P/Invoke，直接要 16 kHz / 16 bit / 单声道 PCM（豆包要求的格式），
  六个 50 ms 缓冲（1600 字节），后台线程 `Pump` 每 8 ms 扫 `WHDR_DONE`，交出去再 `WaveInAddBuffer`；
  停采 `WaveInStop` + `WaveInReset` 后把余下的 done 缓冲交完才 `_stopped.Set()`。`Data` 回调复用同一块 `_copy`，订阅方同步拷走。
  错误码翻成中文：2/6 没有麦克风、3/4 被占用或系统不让用、32 不支持格式。没有录音设备时**构造函数**里的 `waveInOpen` 就抛，
  所以 `VoiceInputManager.BeginSession` 把 `new MicrophoneCapture` 和 `Start()` 放在同一个 `catch (MicrophoneException)` 兜底里
  （2026-12-18 晚 1.1.18 在没麦克风的电脑上触发语音直接弹未处理的异常：采集器建在 try 外面）；
  打不开只在浮层提示原因（如「电脑上没有找到麦克风」）并记日志，会话不建立。
- **协议** `Speech/AsrProtocol.cs`（全 `public`，可单测）：
  - 帧头 4 字节：`0x11`（protocol 1 | header size 1×4）、`(type<<4)|flags`、`(serialization<<4)|compression`、0，整数全大端；
    客户端 JSON 和音频帧都 gzip（`compression=1`），服务端响应按压缩位判断解不解 gzip。
  - 类型：`0b0001` full client request（JSON）、`0b0010` audio-only、`0b1001` 服务端响应、`0b1111` 错误帧（header + 4B code + 4B size + UTF-8 消息，无 seq）。
    flags：`0000` 无序号、`0001` 正序号、`0010` 末包无序号、`0011` 末包负数序号；带序号时 header 后跟 4B seq，再 4B payload size。
  - `BuildFullClientRequest(json, seq)`、`BuildAudioPacket(pcm, seq, last)`、`BuildRequestJson(live, smooth)`、`Parse(frame)`。
    请求体：`user.uid="bobime"`、`audio{format:"pcm",codec:"raw",rate:16000,bits:16,channel:1}`、
    `request{model_name:"bigmodel",enable_itn:true,enable_punc:true,enable_ddc:smooth,show_utterances:true}`；
    实时档再加 `enable_nonstream:true,result_type:"full"`。
  - 响应解析：`code != 0` 或错误帧 → `AsrException(code, AsrErrors.Describe(code, detail))`；
    负载 JSON 的根就是 `{"audio_info":…, "result":…}`（`result` 可能是对象或数组，取 `text` 和 `utterances[{definite,text}]`）；
    是不是最后一包看帧头 flags 的 `0b0010` 位（`0010` / `0011`），负载 JSON 里没有这个标志。
    官方 demo「输出示例」里的 `payload_msg` / `is_last_package` 是 Python `Response` 对象的字段（`to_dict()` 的输出），不是线上 JSON。
    `AsrErrors.Describe` 翻中文：45000001 参数、45000002 空音频、45000081 等包超时、45000151 格式、55000031 繁忙、550xxxxx 服务内部；
    `DescribeConnectStatus`：401/403 → API Key 不对或没开通、404、429、其他 HTTP 状态，0 → 连不上。
- **连接** `Speech/DoubaoAsrSession.cs`：`ClientWebSocket`，`KeepAliveInterval = 20s`；开 `Options.CollectHttpResponseDetails` 才拿得到握手状态码，
  连接失败时 `HttpStatusCode` 交给 `AsrErrors.DescribeConnectStatus` 翻成中文。三个头 `X-Api-Key`、`X-Api-Resource-Id`、`X-Api-Request-Id`（新 GUID）。
  - 一句话：`wss://openspeech.bytedance.com/api/v3/sauc/bigmodel_nostream`（`WholeEndpoint`）；
    实时：`wss://openspeech.bytedance.com/api/v3/sauc/bigmodel_async`（`LiveEndpoint`）。
  - `SendAudioAsync` / `ReceiveAsync` 用 `.AsMemory()` + `.AsTask()` 绑 Memory 重载（ArraySegment 那组已过时）；
    接收端按 `EndOfMessage` 攒一整帧再 `Parse`。`DisposeAsync` 发 Close 最多等 800 ms，然后 `_ws.Dispose()`。
- **整句（Whole）**：`RunWholeAsync` 等 `StopSignal` 或 60 s 上限（到点先 `_hotkey.Abort()`，免得状态机还停在 Holding）。
  `Mic.Stop()` 后整段 PCM（`Recorded`，锁着拷）不足 3200 字节（100 ms）提示「说话时间太短，没有录到声音」。
  `RecognizeWholeAsync` 连上后把 PCM 按 6400 字节（200 ms）切片发，最后一片 `last=true`，同时收响应直到帧头标了最后一包；
  整体 20 s 超时（`CancelAfter`）折成 `AsrException(0, "识别超时了…")`。发送放 `Task.Run` 里，接收断了就 `timeout.Cancel()` 并用 `Observe` 看住发送任务。
- **边说边出（Live）**：`RunLiveAsync` 先用 10 s 上限的连接 CTS 连上；接收入站在后台 `Task.Run` 里循环 `ReceiveAsync`，
  解出的 `AsrUpdate` 写进无界 `Channel`，收尾（或出错时 `TryComplete(ex)`）结束；界面线程 `PumpLiveAsync` 用 `ReadAllAsync(Cts.Token).ConfigureAwait(true)` 消费。
  `SendLiveAsync` 把 50 ms 采集块攒成 200 ms 一包送，通道收完把半包当末包送出。
  `ApplyLiveUpdate`：数出前导 `definite` 句数（`Definites`），新增的定稿句追加进 `Pending` 并 `TryFlush`；
  其余拼成 `Draft`（`result_type:"full"` 每帧都是「定稿前缀 + 当前草稿」，所以按定稿句数切片）；服务端没给 utterances 就退回 `update.Text` 存 `Fallback`。
  Hold 档在 `StopRequested` 之前 `TryFlush` 不送字（触发键还按着，送了会拼成组合键），浮层显示 `Pending + Draft`，松手后一次送出；
  Toggle 档定稿即送，浮层只留 `Draft`。收尾时浮层改「正在识别…」、关麦，等发送最多 5 s（卡住就掐接收），等 `pump` 最多 10 s，
  超时取消接收、已定稿的照样上屏；`FinishLive` 把 `Draft`（或没有 utterances 时的 `Fallback`）一起送掉。出错时 `FlushBeforeError` 只送已定稿的。
- **上屏** `Commit` / `FlushCommit`：修饰键（VK 0x10/0x11/0x12/0x5B/0x5C，`GetAsyncKeyState`）还物理按着就用 30 ms 的 WinForms `Timer` 等，
  最多 80 次（约 2.4 s）后硬送；否则 `TextInserter.SendText(text)`。按住说话松开后送字不会跟还没抬起的 Ctrl 拼成快捷键。
- **浮层** `Speech/VoiceOverlayForm.cs`：`Screen.FromHandle(GetForegroundWindow()).WorkingArea` 水平居中，纵向锚在工作区 0.64 高度处（`VerticalAnchor`）；
  窗口以「状态行 + 竖条」这一块的高度 `_headHeight` 居中，正文往下长不挪竖条；`SetWindowPos(HWND_TOPMOST, SWP_NOSIZE|SWP_NOACTIVATE)`。
  `ShowListening`（红点「正在听…」+ 提示 + 红色竖条）、`ShowWorking`（蓝点「正在识别…」+ 蓝色竖条慢波）、`ShowNotice`（红字原因，无竖条，4.5 s 自动收）、
  `SetText`（只换正文）、`SetLevel`（录音音量 0–1，只记目标值）。
  竖条 `BarCount = 15`、宽 7 间距 6、最高 52 px（两头圆的胶囊），33 ms 的 `Timer`（`AdvanceWave`）按权重（中间 1、两端约 0.4）算每根高度：
  录音时 `_level` 快升慢降，再叠每根错相的起伏和静音时的轻微呼吸（`_listening`）；识别时换成 `sin(_phase*0.35 - i*0.55)` 走过的慢波；`Invalidate(_waveRect)` 局部重绘。
  音量 `Speech/VoiceLevel.cs`：16 bit 单声道 PCM 一窗 RMS 折 dB，−50 dB → 0、−10 dB → 1；`MicrophoneCapture.Data` 回调里（整句、实时两路）算完 `_post` 回界面线程，
  核对 `ReferenceEquals(_session, s)` 还是当前这次会话才调 `SetLevel`（上一段录音迟到的音量不画到新会话上）。
  正文先按单行量：≤ 520 px 按实际宽度收窄，超了固定 520 px 再按 `WordBreak` 量高——量画同一宽度，换行位置才对得上。
- **API Key** `Speech/VoiceCredential.cs`：`%APPDATA%\BobIme\voice-key.txt`（纯文本一行、UTF-8 无 BOM），空串就删文件。
  `settings.json` 里没有这个字段、`AppSettings` 没有这个属性，所以导出配置、恢复默认、安装包都带不走它。
- **取消与边界**：切前台（`OnForegroundChanged` 先忽略自家 `WS_EX_NOACTIVATE` 浮层，再调 `_voice.Cancel`）、打开设置、停用输入法、退出（`Dispose`）都调 `_voice.Cancel(reason, detail)`（`Abort` + `CancelSession`，`reason` 和可选 `detail` 只进日志）。前台事件只在真有会话（`HasSession`）时才读 `WindowInfo.Describe(hwnd)`（句柄、进程名、窗口类、自家、NOACTIVATE）附在取消行后的括号里，平时换前台不读窗口信息也不写日志。
  后台 Task 不裸奔，异常用 `Observe` 看住（`ContinueWith(OnlyOnFaulted|ExecuteSynchronously)` 里读 `t.Exception`）。
- **日志** `Speech/VoiceLog.cs`：按天写到 `%APPDATA%\BobIme\voice-2026-12-19.log`（和 `settings.json` 同目录；旧的固定名 `voice.log` 不再写），一行一条带毫秒时间戳；单日超过 256 KB 时旧文件改名成同日期 `voice-2026-12-19.old.log`，新建当天文件时删掉早于最近 7 天（`KeepDays = 7`）的 `voice-yyyy-MM-dd.log` 与 `.old.log`；写失败静默，绝不记 API Key。每次启动拿到单实例锁后，当天的 `voice`/`translate` 日志各记一行 `启动：Bob 五笔 {版本}（源码 {commit}）`（`UpdateChecker.CurrentBuild`，没有提交号时只有版本）。
  埋点都在界面线程或后台接收/发送任务上，抓音回调 `ReportLevel` 只累计 `Session` 的字节数/块数/电平（峰值、总和），停麦后在 `Finish` 里汇总写入：
  - 开始（模式 / 触发方式 / 顺滑 / 资源 ID / API Key 字符数）、开始被跳过（程序正在退出 / 语音未启用及缺的条件或开关关着 / 上一段还没收尾）、触发键按下被吞掉但没开始、麦克风打不开、录音结束（字节、时长、块数、音量峰值与平均 dBFS，−50 dBFS 以下记为 `≤-50`）、取消及来源（前台窗口变了 / 打开设置 / 停用输入法 / 程序退出 / 语音开关已关闭 / 触发键取消；「前台窗口变了」真取消了会话时后面括号带事件窗口详情 `hwnd=0x…，进程=…，类=…，自家=…，NOACTIVATE=…`）。
  - 排查「停一阵不用，第一次按触发键没反应、第二次才好」（2026-12-19）：`Speech/MissedKeyUpProbe.cs`（纯逻辑，单测覆盖）记着触发键上一次按下之后有没有见到抬起；
    系统连发两次 keydown 最多隔 1 秒（首次延迟上限 1 s、之后间隔上限 0.4 s），没见到抬起却隔了 1.5 秒以上才来的触发键按下是新按下（`RepeatGapMs = 1500`）。
    `VoiceInputManager.OnKeyDown` 先喂探针再问 `VoiceHotkey`：探针说是新按下、而热键回「吞掉但没动作」（`_ignoreUntilUp` 或 `Holding` 残留），
    就 `_post` 回界面线程记「触发键(vk 0x..)按下被吞掉但没开始：热键停在『等它抬起』的旧状态，上一次抬起多半没传到钩子」（钩子回调里只派活，不写文件）。
    `BeginSession` 三道闸门（退出 / 未启用 / 上一段还没收尾）早退时记「开始被跳过：{原因}」，未启用时带上 `BlockReason` 缺的那样。
    对照当天的 `voice-yyyy-MM-dd.log`：第一次按的时刻一行都没有 → 键没走到语音逻辑（多半是显示器关闭/睡眠后唤醒的那一下被 Windows 自己吃掉，任何钩子都收不到）；
    有「按下被吞掉但没开始」→ 状态机残留等抬起记号；有「开始被跳过」→ 走到了开始但被闸门挡下；有「开始：」再接失败原因 → 麦克风/识别环节。
  - 整句：已连上耗时与发送字节/包数、每帧响应的文本字数/分句数/最后一包/文本片段、没等到最后一包服务端就关连接、结果为空（界面提示「没有听清」）、完成耗时与字数、出错 `code` 与消息、20 s 超时。
  - 实时：已连上耗时 / 连接超时、每帧响应摘要、服务端先收尾、发送完毕包数、发送卡住 / 最后一句没回 / 5 分钟上限各分支、出错、结束共上屏字数。
  - 通用：`Commit` 记上屏字数与文本片段（`VoiceLog.Clip` 截 80 字、换行压成空格）；`DoubaoAsrSession.ReceiveAsync` 解析失败时记整帧长度和前 64 字节十六进制。
  - 设置页测试麦克风：`麦克风测试：开始`、结论与统计（录音毫秒、块数、字节、峰值与平均 dBFS）、打不开的原因。
- 单测在 `tests/BobIme.Core.Tests/VoiceTests.cs`（协议帧拼装/解析、错误码映射、状态机各档、触发键抬起丢失判定 `MissedKeyUpProbe`、凭证文件读写、日志追加/截断/轮转、麦克风测试判定 `MicrophoneTest.Record`/`Finish`、启用门槛 `VoiceAvailability.CanEnable`/`BlockReason`）；
  麦克风、WebSocket 实连和浮层外观没有真机冒烟。
- **托盘的「启用语音输入」勾选项**：原叫「语音输入」，2026-12-19 晚改名；和设置里的「启用语音输入」是同一个 `_settings.VoiceEnabled`，`ImeApplicationContext.ToggleVoice`
  翻转后写 `settings.json`（`SaveSettings`，写失败弹框说明只在本次运行有效），再 `_voice.Configure(_settings, _voiceKey)` 接上新状态并 `SyncStatus()` 刷勾；
  没有麦克风或没填 API Key 时菜单项置灰不可点，原来的勾开弹 Yes/No「要现在打开设置去填吗？」已删（`RefreshVoiceGate` 挡在门口）。
  `SyncStatus` 和菜单 `Opening` 都走 `RefreshVoiceGate`：按 `VoiceAvailability.CanEnable` 决定亮不亮，挡着时若配置里还留着 `VoiceEnabled=true` 就收回、`Configure` 并写回配置。触发键仍然只在输入法启用（`_controller.Enabled`）时接管按键。

## 翻译

2026-12-19 接入豆包（火山引擎）机器翻译大模型，两个入口（截图翻译、翻译窗口）加一个设置页「翻译」。默认关闭：`TranslateEnabled` 关着时钩子不吞任何键、不联网。
同日晚改成**路线一**：不再走本机 Windows OCR + 机器翻译接口 `matx_translate`，截图翻译改为把框选出的截图整张发给火山方舟（豆包）多模态大模型 `doubao-seed-2-0-lite-260428` 一次换回带坐标的文字块，客户端把译文原位盖回截图上（点块复制译文）；翻译窗口也换成方舟模型的纯文本对话（当晚后来改用更快的 `doubao-seed-2-0-mini-260428`，见下）。旧的 `ScreenOcr.cs`、`OcrText.cs`、`TranslateResultForm.cs` 已删。
`AppSettings` 多了 `TranslateEnabled`、`TranslateScreenshotKey`（默认 `Ctrl+Alt+A`）、`TranslateWindowKey`（默认 `Ctrl+Alt+T`）、`TranslateTarget`（默认 `auto`）；
导入文件认身份的身份标记多了 `translateEnabled`，`Normalized()` 跑 `TranslateProtocol.NormalizeTarget`（不认得的语言代码回落到 `auto`）。

- **协议** `Translate/TranslateProtocol.cs`（全 `public`，可单测）：
  - 端点 `POST https://ark.cn-beijing.volces.com/api/v3/chat/completions`，头 `Authorization: Bearer <key>`。模型 `VisionModel` = `doubao-seed-2-0-lite-260428`（截图翻译，2026-12-19 实测：默认思考约 11 s；`thinking: disabled` 后 4.4–4.6 s（1440×440 图 + `json_object`），prompt ~1580 / completion ~218 tokens，按 0.6/3.6 元每百万 tokens 粗算 ~0.0017 元/张）；`TextModel` = `doubao-seed-2-0-mini-260428`（翻译窗口）。**文本模型换 mini 的实测**（2026-12-19 晚，同一 Key 连方舟，`thinking: disabled`，9 条中英日法长短样本）：mini 首字 0.3–0.8 s / 整句 0.5–1.1 s，lite 首字 0.8–1.5 s / 整句 1.1–2.3 s，时长约减半；译文质量人工比对基本相当（成语等风格化文本 lite 略好）。两模型都必须带 `thinking: disabled`——测试里去掉该参数（等于开思考）lite 变成 2.3–5.6 s、输出 100–216 tokens，mini 也到 1.2 s 且多吐 tokens。`/api/v3/models` 能列出 `doubao-seed-translation-250915`，但 `chat/completions` 报 HTTP 400 不支持该请求，未采用。
  - **改用行格式（2026-12-19 晚，真实英文网页实测后）**：旧的「每行一块 + 完整 JSON 字段」提示词在真实网页上输出 1500–2900 tokens、16–40+ s（GitHub Docs 40 s 超时、MDN 一次 123 s），而且长 JSON 经常结构性出错（`{"box":11, "In this article": …}` 式键值串位、缺 `[` 或 `}`）整段作废 →「看不懂的响应」或 0 块。改成每行一项 `[左,上,右,下,字高] 译文`（同段落多行合并一块、不再输出原文/颜色/粗体/背景色，客户端自己采样背景、算对比色），去掉 `response_format`、`max_tokens: 4096`、超时 90 s：1440×900 的 MDN/GitHub Docs/GitHub 首页/Python.org/PyPI 实测 10.5–18 s、29–50 块、791–1379 out tokens，全部成功；单行写坏只丢一行，译文里带数字/逗号/括号不影响别的行。
  - 请求体（`BuildVisionRequestJson` / `BuildTextRequestJson`，`Dictionary<string,object>` 序列化 + `UnsafeRelaxedJsonEscaping`，中文不转义）：
    `{"model":"…","thinking":{"type":"disabled"},"max_tokens":4096,"stream":true,"stream_options":{"include_usage":true},…}`（视觉那路带 `max_tokens` 且**没有** `response_format`；文本那路两样都没有；2026-12-19 晚两路都改成流式并要 usage，方舟不开 `include_usage` 时流式响应不带 usage、日志 tokens 记 0）；
    视觉：`messages:[{role:"user",content:[{type:"image_url",image_url:{url:"data:image/png;base64,…"}},{type:"text",text:<提示词>}]}]`；
    文本：`messages:[{role:"system",content:<系统提示词>},{role:"user",content:<原文>}]`。
  - **提示词**：`BuildScreenshotPrompt(target)`——「识别图片中需要翻译的文字，{如果原文主要是中文就翻译成英文，否则翻译成简体中文 | 翻译成<语言名>}。」+「按版面合并同一段落的多行文字（区域框覆盖整段）；标题、按钮、菜单项、列表项各自一项，不要把一句话拆成多项。」+「每行输出一项，格式：[左,上,右,下,字高] 译文」+「左/上/右/下是 0-1000 的归一化坐标，以图片左上角为原点；字高是该块单行文字高度占图片高度的千分比。」+「只输出这些行，不要解释、不要编号；装饰性数字、图标内文字可跳过；已经是目标语言的文字不要输出。」；
    实测模型经常不写方括号或用逗号/空格分隔（`317 20 616 43 23 译文`、`379, 27, 510, 50, 25 译文`、`[317, 20, 616, 43, 23] 译文` 都出现过），解析器都认；游戏窗口实测还出现过字高单独写在闭括号后的 `464 11 569 39 [17] 译文`，也认（没认出来前 `[17]` 混进译文、字高变 0，译文被放大到溢出）。
    `BuildTextSystemPrompt(target)`：「你是翻译引擎。{如果原文主要是中文就翻译成英文，否则翻译成简体中文 | 把用户发来的文字翻译成<语言名>}。只输出译文，不要解释，不要加引号或前缀。」
    实测模型会返回照抄原文的恒等块（译文 == 原文），也会对着暗色面板给一个包住整块面板的 box——提示词让「已是目标语言不要输出」，客户端再兜底过滤（见 `TranslateLayout`）。
  - **`font_size_px` 不是像素**：实测是 0–1000 归一化高度（720×220 图上实际 20/16 px 的字报 81/61/60；放大一倍到 1440×440、实际 40/32 px 还是报 70/55/50）。`TranslateBlock.ToPixelRect(Size image)` 把 box 按 图宽/1000、图高/1000 换算成像素矩形。
  - `ParseChatResponse(json)`：读 `choices[0].message.content`、`usage.prompt_tokens`/`completion_tokens` 和 `finish_reason` → `ChatReply(Content, PromptTokens, CompletionTokens, FinishReason)`；带 `error` 对象折成 `TranslateException(code, TranslateErrors.Describe(code, message))`；没 `choices` / 根不是对象 / JSON 坏了 → 「豆包翻译返回了看不懂的响应」；content 空 → 「豆包翻译返回了空结果」。
  - `ParseBlocks(content)`：**先按行格式解析**（每行「[左,上,右,下,(字高)] 译文」，方括号/圆括号/全角括号、逗号/全角逗号/竖线/空白分隔都容忍，坐标可带负号，可选第 5 个字高数字——可在坐标括号内，也可在闭括号后单独写成 `[17]`；手写逐字符扫描，不用正则；字高 >200 视为译文开头的大数字原样保留；只有闭括号没译文的行跳过；坏行跳过不报错；坐标夹到 0–1000 取整；行格式块 `Text=""`、`TextColor=null`、`BackgroundColor=null`、`Bold=false`、`FontSizePx=字高`）。一行都抠不出来时再按旧 JSON 格式兜底：从第一个 `{`/`[` 抠到最后一个 `}`/`]`（容忍 ```json 围栏和前后闲话）；`{"blocks":[...]}` 或裸数组；坏块跳过（box 不是 4 个数字、宽高非正、text/translation 空）；颜色 `#RRGGBB`/`#RGB`/缺 `#` 都认（`ParseColor`），解析不了留空 `null`；`bold` 只认 JSON `true`；`font_size_px` 非数字/负数/NaN → 0；`{"blocks":[]}` 正常返回空表；两边都没有可用块又抠不出 JSON 才抛「看不懂」。`ParseTranslation(content)` 去空白，空即空结果。
  - **流式解析** `ParseStreamDelta(json)` → `StreamDelta(Content, PromptTokens, CompletionTokens, FinishReason)`：读 SSE 每个 `data:` 事件里的 `choices[0].delta.content`（非流式兜底读 `message.content`）和 `finish_reason`；`choices` 为空数组的纯 usage 事件照样收下（`Content=""`）；带 `error` 对象折成 `TranslateException(code, TranslateErrors.Describe(...))`；根不是对象/JSON 坏/缺 `choices` → 「豆包翻译返回了看不懂的响应」。
  - 语言表 `Languages` 32 种（火山引擎文档顺序，`zh-Hant` 中文繁体也在内），`DisplayName` / `IsKnownLanguage` / `NormalizeTarget` 大小写不敏感。
  - **自动目标**：`ResolveTextTarget(target, text)`（翻译窗口）指定了语言就用指定的；`auto` 时 `LooksChinese(text)`（有汉字、且没有假名 0x3040–0x30FF / 0x31F0–0x31FF 和谚文 0xAC00–0xD7AF / 0x1100–0x11FF / 0x3130–0x318F）→ 译成 `en`，其余一律 `zh`。截图翻译没有本地文字可判，自动规则写在提示词里。
  - `TranslateBlock(Left, Top, Right, Bottom, Text, Translation, Color? TextColor, float FontSizePx, bool Bold, Color? BackgroundColor)`；`TranslateOutcome(Translation, TargetLanguage)`；`TranslateException(string code, string message)`（本地错误 code 为空串）；`TranslateErrors.Describe(code, detail)` 按关键字：模型没开通（`not granted`/`not activated`/`modelnotopen`/`notfound`/`does not exist`/`not found`）→「这个 API Key 没有开通豆包模型（…）：请先在火山方舟控制台开通该模型，或换一个已开通的 Key」；`ratelimit`/`rate limit`/`quota`/`too many requests` →「豆包请求太频繁或额度用完了，请稍后再试」；`authentication`/`invalid api key`/`unauthorized`/`api key`/`accessdenied` →「火山方舟拒绝了 API Key：Key 不对或已失效，请检查设置里填的 Key」；其余细节 ≤160 字附在「豆包翻译失败（…）」里，超长/空只留「豆包翻译失败」。`DescribeHttpStatus`：401/403 Key 不对/失效/没权限、404 找不到模型、429 限流、5xx 繁忙、其余「豆包请求失败（HTTP n）」。
- **客户端** `Translate/DoubaoTranslateClient.cs`：静态 `HttpClient` 超时 90 s，流式整段另挂一个 90 s 的 `CancelAfter`。
  `TranslateScreenshotAsync(crop, target, apiKey, ct, progress = null)`（日志场景「截图翻译」）：PNG 存 `MemoryStream` → base64 data URL → `BuildVisionRequestJson` → `StreamAsync`（SSE 整段收完并累计 usage/首字耗时，但不向界面回调半截块；可选 `Action<TranslateWaitProgress>` 只报等待阶段：发请求前报 `WaitingResponse`，每个非空 `delta.content` 累加字符数报 `Receiving`，非流式兜底整段算一次 `Receiving`；`TranslateWaitPhase { None, WaitingResponse, Receiving }`、`TranslateWaitProgress(Phase, ReceivedChars)`）→ 流完 `ParseBlocks(全文)`；解析失败记日志再抛；0 块记日志并抛「没有识别到需要翻译的文字，请重新框选一块带文字的区域。」；成功日志「截图翻译成功：W×H，PNG n KB，N 块，tokens in/out，耗时 ms，首字 F ms」；`finish_reason` 不是 `stop`（如 `length` 截断）时成功/失败/0 块日志里都带 `，finish=…`。
  `TranslateTextAsync(text, target, apiKey, scene, ct, progress)`：`ResolveTextTarget` → 系统提示词 → `StreamAsync`（每段 `delta.content` 用 `IProgress<string>` 报出去，`TranslateForm` 边收边显示）→ `ParseTranslation` → 日志「翻译成功[scene]：target=…，N 字 → M 字，tokens in/out，耗时 ms，首字 F ms」。
  `StreamAsync`：`ResponseHeadersRead` 发请求；状态非 2xx 或 `Content-Type` 不是 `text/event-stream` 时按旧路径整段读、`ParseChatResponse` 解析（错误信封/HTTP 状态映射/日志照旧）、把全文当一段回调；SSE 逐行读 `data:`（空行、`:` 注释、非 `data:` 行跳过），`[DONE]` 收尾，每行 `ParseStreamDelta`（抛 `TranslateException` 时日志记 `code` 和流事件摘录）；最终全文去空白为空 → 记日志并抛「豆包翻译返回了空结果」；返回 `ChatReply`、总耗时、首段非空内容到达毫秒（`firstDeltaMs`）。调用方取消原样抛 `OperationCanceledException`；超时/连不上/流中断翻成中文 `TranslateException`。日志（当天的 `translate-yyyy-MM-dd.log`）**从不记 API Key，也不记图片字节**。
  - 实测（2026-12-19 晚，本机 Key，探针脚本直连方舟）：不开 `stream_options` 时日志 tokens 0/0；开了之后纯文本 18 字 → 69 英文字 70/18 tokens，首字 ~1.2–1.3 s / 总 ~1.6 s（lite）；420×180 截图 2 块 1443/61 tokens，首字 ~1.5 s（第一块先贴出）/ 总 ~2.8 s。**延迟拆解**：本机 DNS 19–33 ms + TCP 6–8 ms + TLS 131–135 ms（冷连接合计 ~156–176 ms），HTTP/1.1；响应的首个字节（SSE 头）与首个正文 delta 几乎同一毫秒到达，说明等待的大头是方舟服务端排队 + 模型首字推理（0.3–1.5 s 随负载波动），不是网络握手或客户端解析；解码本身约 10–30 ms/token，中译英比英译中慢是因为同样字数英文 token 更多（如 18 中文字 → 12–18 out tokens，19 英文字 → 6–10 out tokens）。已发布 1.1.23 还是非流式（整句生成完才显示，空等 1.2–2.3 s）；本地改成 SSE 流式 + `TextModel` 换 mini 后首字 ~0.3–0.8 s、整句 ~0.5–1.1 s，体感明显变快。系统提示词只占 ~50 tokens，prefill 影响可忽略，裁剪提示词不值得。流式改的是「体感等待」不是总时长：文字窗口边出边显示；截图翻译（当时）第一块一到就出现，2026-12-19 更晚改为整段译完再一次性显示并按选区自动适配字号。
- **截图与框选** `Translate/ScreenCapture.cs`、`ScreenshotOverlayForm.cs`：`CaptureVirtualScreen` 按 `SystemInformation.VirtualScreen` 一次 `CopyFromScreen` 拍下整个虚拟桌面。
  框选层是无边框、TopMost、Cover 整个虚拟屏幕的窗口：画上截图、压一层 0x66 暗色，选中的矩形保持原亮度加 2px 蓝框，顶部用圆角药丸提示「拖动鼠标框选要翻译的区域　Esc / 右键取消」——药丸是浅色半透明白底（`#F2FFFFFF`）+ 细灰边 + 轻阴影 + 深字（GDI+ `DrawString` 非 GDI `TextRenderer`，后者直接画到位图上中文字距会乱）。
  左键拖动（≥8px 才算数）、右键 / Esc / 失去焦点（`OnDeactivate`）取消。框选层、结果层和提示条都挂钩子放行名单（见「钩子与注入事件」）。
  `OnOverlaySelected` 在关框选层之前先记下 `overlay.RectangleToScreen(region)` 当结果层的屏幕位置（多显示器、缩放都跟虚拟屏坐标一致）。
- **排版计算** `TranslateLayout.cs`（`public static`，可单测）：
  - `IsNoOp(block)`：译文去空白后和原文相同（忽略大小写）→ 不画；`IsDrawable(block, image)` = 非无改动、像素框宽高 ≥4（原文字号不参与过滤，译文统一按设定字号）；`UndrawableReason(block, image)` 逐条列出被挡原因（译文同原文 / 框 W×Hpx，多条用 `+` 连，能画为空串），`DescribeUndrawable(blocks, image)` 拼成「块1：…；块2：…」给「没有可画的」日志用；`Drawable(blocks, image)` 过滤出可画列表，并把模型重复报的同一段合并掉：去空白后译文有包含关系、长度比 ≥60%、像素框重叠 ≥ 较小块的 8% 视为重复，只留译文更长（一样长留框更大）的那块（模型偶尔把合并过的整段又单独给其中一行再报一遍，两层叠着画会把译文盖花）。`SingleBlock(blocks, image)` 把 `Drawable` 过滤/去重后的块按模型输出顺序把译文用 `\n` 拼成**整次框选唯一的区块**：坐标 `(0,0,1000,1000)` 覆盖整张截图，`Text=""`、颜色/粗体/原字号全空，结果层只按这一整块排版和取色；没有任何可画块时返回 null。
  - 字号常量与换算：`DefaultOverlayFontPt = 10`、`MinOverlayFontPt = 6`、`MaxOverlayFontPt = 72`、`ClampOverlayFontPt(fontPt)` 把越界的最小字号夹回范围；`OverlayFontPx(fontPt, dpiY) = fontPt × dpiY / 72`。设置项「最小字号」（`AppSettings.TranslateOverlayFontPt`，默认 10pt）是整次框选唯一区块的**最小字号**：结果层用 `FitOverlayFontPt` 按返回字符和实际折行测量向上找能填满整个选区的最大整数磅值（上不封顶，不受设置范围上限 72 约束），缩到最小字号仍溢出才用最小字号 + 滚动条；完全忽略模型报的 `FontSizePx` 和原文字号（`FontSizePx` 仍照常解析保留）。按屏幕 DPI 换成 GDI+ Pixel 像素（10pt：96 DPI≈13.33px、120 DPI≈16.67px），排版和绘制共用同一个像素字号，不会因两边 `Graphics` 的 DPI 不同错位。
  - `GrowToMinHeight(box, minHeight, bounds)`：原框比一行译文还矮时（小字原框），以原框中心为基准把高度撑到当前字号的 `minHeight` 并夹在图片范围内，避免裁掉半行（先撑高再右扩，否则单行永远判超框、右扩不会成功）。
  - `SampleBackground(bitmap, box)`：取**框内**出现最多的颜色当背景色：先按每通道高 5 位分桶（32³）找主桶，再在主桶里取精确众数（`>>3` 后低 3 位共 512 格）。`Format32bppArgb` 走 `LockBits` + `Marshal.Copy` 逐行读像素的快速路径（同样是分桶 + 主桶精确两遍，3000×1500 实测 27 ms；等待态要在模型返回前立刻出画面，不能逐像素 `GetPixel`），其他像素格式或负步长退回原来的 `GetPixel` 路径。不用每通道中位数：ClearType 彩边贴着字形会把三通道中位数分别拉偏，纯白底上会盖出淡粉/淡绿/淡灰补丁；纯白或纯色底在无损截图里是重复次数最多的精确颜色。框和图片没交集返回 null（调用方退到模型报的 `bg_color`，再退白）。不取框外一圈：游戏窗口实测模型的框常常贴得很紧、压到上一行文字或深色分隔条上，框外一圈采到的多是相邻内容，会把羊皮纸底色采成深棕、上面再画白字。`ContrastColor(bg)`：按 WCAG 相对亮度（sRGB 线性化 `s ≤ 0.03928 ? s/12.92 : ((s+0.055)/1.055)^2.4`，权重 0.2126/0.7152/0.0722）≥ 0.1791 用黑字，否则白字——黑白对比度相等的分界点；旧的 `0.299R+0.587G+0.114B < 140` 阈值会在中等亮度金棕色羊皮纸上选白字（白字发飘），黑字对比度其实更高。
  - `WrapAtFont(text, width, fontPx, boxHeight, measure, widthForLine = null)` → `WrappedText(Lines, LineHeight, ContentHeight, Overflows)`：按给定字号折行，`LineHeight = measure("国Ag", px).Height`，`ContentHeight = LineHeight × 行数`，`Overflows = ContentHeight > 框高 + 0.5`；溢出由结果层加滚动条，块不再被跳过。可选的 `widthForLine(int lineIndex) → 该行最大宽度` 逐行决定行宽（结果层顶部几行用它收窄来避让右上角图标）。
  - `FitOverlayFontPt(minFontPt, overflowsAtPt)` → `int`：整选区自动选字号。先把最小字号夹回 6–72；最小字号仍溢出就返回最小字号（由结果层加滚动条），否则从最小字号起按 2 倍向上找溢出点再二分，按 `overflowsAtPt(pt)`（调用方传实际 `WrapAtFont(...).Overflows`）找最大不溢出整数磅值（可超过 72pt，搜索保护上限 2048pt 只为防死循环）。不按字数估算，按返回字符的实际折行结果选。
  - `WidthToFitAtFont(text, box, maxWidth, fontPx, measure)` → `float?`：原框在当前字号下溢出时，试着右扩到 ≤ maxWidth，若能在不溢出的前提下放下，二分（24 次、0.05px）找能单屏放下的最小宽度；原框已放得下、或扩满 maxWidth 仍溢出（该滚还得滚）返回 null（结果层保持原框+滚动条，不白扩也不缩字）。
  - `WrapLines(text, maxWidth, size, measure, widthForLine = null)`：先按 `\n` 分段；空格不落行首；CJK/全角/假名/谚文（0x2E80–0x9FFF、0xAC00–0xD7AF、0xF900–0xFAFF、0xFF00–0xFFEF）每字可断，拉丁字母/数字连词，整词放不下才拆字；行尾空格 trim；每行的可用宽度由 `widthForLine` 取（缺省用 `maxWidth`），拆字时也按该行宽度。
  - `BlockAt(blocks, image, point)` 倒序命中，没中返回 -1（结果层点击/悬停改用扩宽后的 `DrawnBlock.Box`，`BlockAt` 仍给旧逻辑和单测用）。
- **调度** `Translate/TranslationManager.cs`（`internal sealed`，`IDisposable`）：
  - 钩子线程 `OnKeyDown(key)`：两个快捷键都是组合键形态（`IsCombo`），`Matches(vk, ctrl, alt, shift)` 命中就吞掉并 `_post` 回界面线程；
    `_heldVk` 认出按住不放的自动连发只触发一次，`OnKeyUp` 松开清掉；`_heldDownAt` 记最近一次命中的时间，
    隔了 `LowLevelKeyboardHook.RepeatGapMs`（1.5 s）以上的同键按下当成抬起丢了之后的新按下重新派活（见「钩子与注入事件·抬起丢了不赖死」）。
    `Program.OnKeyDown` 在整窗放行判断之后、语音之后、`_controller` 之前问它。
  - `Configure(settings, apiKey, microsoft = null, xfyun = null)` 由 `Program` 在启动和每次保存设置后调用，记下 `_engine` / `_textProvider` 和清理过的三份凭据（豆包 Key 与微软、讯飞凭据）；没启用时两个键都当 `KeyBinding.None`。`_overlayFontPt = ClampOverlayFontPt(settings.TranslateOverlayFontPt)`（默认 10，范围 6–72，作为结果层字号下限），下次截图新建结果层时带过去。`_prepare`（`Program.PrepareForTranslate`）弹窗前收起候选窗、清掉组合、取消语音。
  - `BeginScreenshot()`（快捷键和托盘「截图翻译」共用）：已有框选层在开就不重复开；缺凭据（`MissingCredentialNotice()` 按引擎和文本服务返回豆包 / 微软 / 讯飞缺哪项的提示，必应网页翻译返回空串；本机 OCR 引擎走 `TextTranslateRouter.MissingCredentialNotice`）不截屏，直接在鼠标旁弹提示条；截屏失败（`Win32Exception` / `ExternalException`）同样提示条 + 日志。
    框选完成后在关框选层之前先 `Clone` 出选区（`Format32bppArgb`）并记下选区的屏幕矩形，再关框选层、释放整张截图。
  - `ShowWindow()`（快捷键和托盘「翻译…」共用）：复用还活着的翻译窗口，没有就 `new TranslateForm(_target, TranslateWithKeyAsync)` 并 `Show()`。
  - `RunScreenshotTranslationAsync(crop, screenRegion)`：每次新任务取消上一回的 `_pendingShot`、关掉上一张结果层 → 立即 `new TranslateOverlayForm(crop, screenRegion, [], _overlayFontPt, waiting: true, ownsCrop: false)` 铺满框选区域显示等待态（整个选区填成采样背景色 + 中央旋转等待环，取代原来的「正在翻译…」白色提示条；裁图暂由调度层 `owned` 持有，防止等待中用户关窗释放位图而工作线程还在读）→
    `Task.Run` 里按引擎二选一：豆包走 `DoubaoTranslateClient.TranslateScreenshotAsync(crop, _target, _apiKey, ct, onProgress)`；本机 OCR + 云端翻译走 `LocalOcrTranslateClient.TranslateScreenshotAsync(crop, _target, _textProvider, _microsoft, _xfyun, ct, onProgress)`（2026-12-20 新增，见下条「可选第二翻译引擎」），两者都等整段回复解析完（不逐行/不流式贴结果，期间只显示等待态）；`onProgress` 在后台线程被调，用 `_post` 派回界面线程、核对 `ReferenceEquals(_resultOverlay, overlay)` 且未释放后才 `overlay.SetWaitingProgress(update)`；回来后先核对该任务仍是 `_pendingShot` 且等待层未释放；`TranslateLayout.SingleBlock(blocks, crop.Size)` 为 null 时记日志 `截图翻译：模型返回 N 块，没有可画的（target=…；块1：…；块2：…）`（目标语言与每块 `UndrawableReason`），在同一个结果块上 `overlay.ShowError("没有找到需要翻译的文字：可能已经是目标语言，或者文字框太小了。")` 直接显示（不另弹提示条）；否则 `overlay.UpdateDrawable([single])` 在同一窗口原地切成译文（等待环停掉、选区不闪回原文；背景/前景沿用等待阶段首次采样缓存，结果层按设定的最小字号自动放大到填满选区），`overlay.TakeCropOwnership()` 把位图所有权转交结果层并 `owned = null`，日志补「整选区一次显示，字号 Xpt（最小字号 Ypt）」。等待层被用户 Esc / 右键 / 失焦关掉时 `FormClosed` 置空 `_resultOverlay` 并取消这次 `cts`，`OperationCanceledException` 静默，不再另弹提示条。
    `TranslateException` / 其他异常都走 `ShowOverlayError`：等待层还在就 `overlay.ShowError(ex.Message)`（其他异常记日志并前缀「翻译失败：…」），在这个块里停掉等待环、铺采样背景并用红字显示原因；只有等待层还没建出来（`overlay is null`，构造前失败）才退回提示条，用户已自己关掉等待层则静默；错误态不读裁图，`finally` 释放还没交出去的 `crop`（含 `ShowError` 的情况）、清 `_pendingShot`、`cts.Dispose()`。
  - 翻译窗口 `TranslateForm` 和结果层 `TranslateOverlayForm` 都是普通置顶小窗/无边框窗，弹出来用 `WindowFocus.Force` 抢前台：
    `AttachThreadInput(当前线程, 前台的线程)` + `BringWindowToTop` + `SetForegroundWindow` + `Activate`，再从热键/托盘这种后台触发的场景拿回键盘焦点。
  - `Dispose`：取消 `_pendingShot`、关框选层、关结果层、关提示条、关翻译窗口、取消钩子放行。
- **结果层** `TranslateOverlayForm`（「截图翻译」，无边框、TopMost、铺满框选区域的屏幕矩形，默认持有框选位图并在 `Dispose` 时释放）：
  - 构造时排版：每次截图翻译只有一个区块（`SingleBlock` 给的是整张归一化 `1000×1000`，`ToPixelRect` 后裁到图内即整个框选区）；背景色 `SampleBackground(整块) ?? bg_color ?? 白`，文字色用模型报的 `text_color`（与背景色差 `|ΔR|+|ΔG|+|ΔB|` < 90 时改用 `ContrastColor(背景)`；行格式没有颜色，直接采样 + `ContrastColor`），整块只取一次背景和前景；样式按区块缓存（`StyleKey` 忽略 `Translation`，`_styles`），同块重排也沿用首次采样结果不重复取色。字号以设置项「最小字号」为下限（构造参数 `fontPt` 默认 10、夹在 6–72，`_overlayFontPt` → `_overlayFontPx = OverlayFontPx(_overlayFontPt, dpiY)` 只作字号下限/通用多块字号）；整块铺满选区时 `FitSelectionFontPt` 以实际 `WrapAtFont` 测量调用 `TranslateLayout.FitOverlayFontPt` 向上选能填满整个选区的最大整数字号 `_fittedFontPt`（暴露 `FittedFontPt`，上不封顶，不计粗体/原文），缩到最小字号仍溢出才滚动；顶部几行通过 `WrapAtFont(..., widthForLine)` 给右上角图标让位（`IconAvoidingWidths`：前 `ceil((上边距 + 按钮 + 间隙) / 行高)` 行收窄 `min(图标区总宽, 45% 框宽)`，其余行全宽；滚动重排同样避让）。字体统一 Microsoft YaHei UI `GraphicsUnit.Pixel`，行高 `font.GetHeight`，按（粗体, 字号）缓存。排版按选中字号以整块宽 `WrapAtFont` 折行；仍溢出且不止一行 → 这一块自己的滚动条：按 `框宽 - ScrollbarReserve(11px)` 重新折行，视口裁在整块内，右侧一条 5px 宽竖向滚动条（轨道 inset 2px、淡前景色；滑块半透明前景色、最少 16px 高），滚动范围 `ContentHeight - 框高`；单行且行高略超框高的不滚动、顶对齐画。最终覆盖矩形由整块框外扩 2px（`CoverInflate`）再裁回图内，即整张选区。整块铺满图时文字从左上角顶对齐排（不垂直居中），可滚动时从框顶按 `ScrollOffset` 上移裁切；`GrowToMinHeight` / `WidthToFitAtFont` / 增量右扩重排仍保留在通用多块排版路径（单测覆盖），整块铺满图时撑高/右扩都不会改变框。
  - **等待态**（`waiting: true`，用于模型返回前）：不画原图，`PrepareWaiting` 用整张裁图采一次背景/前景（基线块写进 `_styles`，结果块沿用同一采样），`OnPaint` 整窗填 `_waitingBackground`，中央画旋转等待环：直径 `clamp(最短边×0.35, 12×scale, 40×scale)` 且不超过 `最短边−4×scale`，线宽 `min(max(2×scale, 直径×0.1), max(1, 直径−1))`，底环前景色 α42、弧前景色 α235 扫 250° 圆头（`scale = dpiY/96`，前景取 `ContrastColor(背景)`）；`OnShown` 启动 30 ms `Timer`，只 `Invalidate` 等待环外接矩形，角度 = `Stopwatch` 秒数×360° mod 360。此时 `_drawn` 为空、不画右上角图标，左键/滚轮/Ctrl+C 无响应，Esc/右键/失焦关闭。
    **等待状态文字**（「已发送，等待豆包响应…」「豆包已响应，正在接收译文（已收到 N 字）…」）：`SetWaitingProgress(progress)` 只记录最新阶段、该阶段首次被观察到的 `_spinnerClock` 毫秒和最大已收字数，不当场换字；`AdvanceWaitingStatus()`（由 30 ms 定时器每跳和 `DrawWaiting` 调用，无消息循环的离屏 `DrawToBitmap` 也能解析）要求新阶段连续停留 `WaitingStatusDelayMs = 400` ms 才升级显示，所以很快被下一阶段顶替的转瞬状态（如响应头很快到、deltas 立刻开始）永远不显示；`Receiving` 显示期间字数变化要隔 `WaitingCountUpdateMs = 500` ms 才刷新一次（`_shownWaitChars`），避免数字狂跳。`WaitingStatusText(phase, chars)` 生成文案（`Receiving` 且 0 字时不带字数）；`DrawWaiting` 调 `DrawWaitingStatus` 在等待环下方（间距 `WaitingStatusGap = 10`、左右 `WaitingStatusMargin = 12`）居中画一行 `_pillFont` 字（前景色 α220），块高放不下这一行（`top + lineHeight > 底 - 4×scale`）就不画，块窄时 `FitWaitingStatusText` 逐字裁短加 `…`（连 `…` 都放不下则不画）。定时器 `AdvanceWaitingStatus()` 返回文字有变就整窗 `Invalidate()`，否则仍只刷等待环。`UpdateDrawable`/`ShowError` 清空 `_waitingStatusText`。`UpdateDrawable` 收到非空块表即退出等待态、停表并按正常路径排版绘制（等待态下 `_drawable` 为空，追加路径直接排版新块），`FittedFontPt` 为最终自动适配字号。`ownsCrop` 默认 `true`（关窗释放裁图）；等待阶段构造传 `ownsCrop: false` 避免关窗提前释放仍在被请求线程读取的裁图，`TakeCropOwnership()` 后 `Dispose` 才释放。
  - `OnPaint`：等待态走 `DrawWaiting`（填 `_waitingBackground` + 旋转环 + `DrawWaitingStatus` 状态行，不画图标）；错误态走 `DrawError`（填 `_waitingBackground`，裁到内容区按 `_errorScroll` 逐行画红字错误 `_errorLines`，右上角只画关闭图标）；正常态 `DrawImageUnscaled(_crop, 0, 0)` 打底；逐块先用背景色填覆盖矩形（单块即整张选区），再 `SetClip(框)` 里 `DrawString(GenericTypographic + NoWrap)` 逐行画译文（起点 `DrawnBlock.TextStartY`：整块顶对齐、可滚动 `框顶 - ScrollOffset`），可滚动块再画轨道和滑块；最后 `DrawIcons` + `DrawFeedback`（不再画底部提示药丸和「复制全部」）。
  - 右上角图标：`IconsFor` 按 DPI 缩放（`scale = dpiY/96`：28px 圆角按钮、间距 6、边距 8、字形 14），宽度不够或图标区超过框宽 35% 时整体等比缩小；关闭在右、复制在左，都贴 `ClientSize` 右上角。`DrawIcons`：常规/悬停用前景色 α26/58 底 + α36/64 细边圆角按钮，复制图标是两枚叠放圆角矩形轮廓、关闭是圆头 X；复制成功置 `_copyDone` 1.5 s 把复制图标换成对勾（`FlashCopyDone`，点复制图标 / 点文字 / `Ctrl+C` 都走）；剪贴板被占用（`ExternalException`）置 `_copyError` 2.2 s，在块内底部居中用淡红小条（`#F8FFF1F0` 底、半透明红边 α0x4D、`ErrorColor` 字、圆角 8px）显示「复制失败：剪贴板被别的程序占用了」（`DrawFeedback`/`DrawErrorChip`，仅这一种瞬时反馈仍用小药丸）。错误态不画复制图标，只画关闭；图标前景取 `_drawn[0].Foreground`（没有块/等待/错误时取 `_waitingForeground`），`ErrorColorFor` 按背景亮度选 `ErrorColor` 或 `ErrorTextOnDark`（深底浅红 `#FF9E96`）。错误文字排版 `PrepareErrorLayout`：内容区左右下留 `min(16×scale, 最短边×15%)` 边距、右缘避开关闭图标；错误提示不随译文放大填满整块：以 max(最小字号, 12) 为上限（夹 6–72），用 `FitOverlayFontPt(6, pt => pt > 上限 || 实际溢出)` 放得下就停在上限、放不下再缩到 6pt，仍溢出可滚轮。
  - `UpdateDrawable(blocks)`（当前调度只在等待态结束切译文时调用一次；通用增量重排实现保留并单测覆盖）：按 `TranslateBlock` 值比较旧/新块表的最长公共前缀。完全相同直接返回不重绘；新表是旧表前缀 + 追加块时走 `AppendLayout`，只排版新增块并复用旧 `DrawnBlock`（滚动位置、字体、样式都在），再只对**之前右扩过**且竖向与新增块重叠、`新增块左缘 - CoverInflate < 旧框右缘` 的旧块重排（新表已含全部块，`MaxRightEdge` 结果与整表重建一致）；顺序/内容变化或删块时退回整表 `PrepareLayout`（滚动位置按忽略译文的 `ScrollKey` 保留并夹到新范围；单块译文增长即走这条，滚动位置不丢），最后 `Invalidate`。`LayoutBlock` / `FitSelectionFontPt` 每次排版按最终字号重算 `IconAvoidingWidths` 和图标矩形。
  - 交互：左键点右上角关闭图标 / 点选区外（`OnDeactivate`）/ `Esc` / 右键关闭；左键点复制图标或点文字块 → `Clipboard.SetText(译文)`（`ExternalException` → 块内底部淡红小条显示复制失败 2.2 s）；`Ctrl+C` 同复制图标（仅在正常结果态有效，等待态与错误态无响应，按键一律吞掉）；`OnMouseMove` 在图标或可点文字块上变手型，离开清悬停并只重绘图标区（`InvalidateIcons`）；`OnShown` 抢焦点；`OnActivated` 置 `_activated`，`OnDeactivate` 时若已经激活过且未释放就 `Close()`——点桌面上框选区外任何地方、切到别的窗口都会关掉；结果层从框选完成起就以等待态存在，关掉会取消这次请求；`_activated` 挡掉「刚 Show 还没激活就被 Deactivate 误关」。等待态只留右键/Esc/失焦关闭。错误态响应关闭图标/右键/Esc/失焦，文字溢出时滚轮滚动 `_errorScroll`（步长 `MouseWheelScrollLines × _errorLineHeight`，没有溢出不滚）；不响应复制/点文字。可滚动块：鼠标滚轮在块上滚（`SystemInformation.MouseWheelScrollLines` 行/格、缺省 3 行，`e.Delta / 120` 格）、拖滑块或点轨道居中跳转后继续拖（`_dragBlock` + `Capture`，松开或失去捕获清掉，滚轮/拖动 `Invalidate`）；滑块与轨道点击不触发复制；复制图标优先于滚动条和点文字。
- **提示条** `TranslateNoticeForm`：仅在结果层还没开出来时兜底（缺 API Key、`BeginScreenshot` 截屏失败、等待层构造前就异常；框选完成后的等待、译文、无文字/失败错误都在结果块里显示，不再用它）：无边框 TopMost 小胶囊，`OnLoad` 把窗口 `Region` 裁成圆角 8px，`OnPaint` 画同色细边；浅色底（普通白底 `InkColor` 字，出错淡红底 `#FFF4F3` + 深红字），不再是黑底白字；标签最多 460px 自动换行、整体 AutoSize；有框选矩形时水平居中在矩形上方 16px，没有时在鼠标下方 24px，都夹在虚拟屏内；左键或 Esc 关闭，`OnShown` 抢焦点。
- **翻译窗口** `TranslateForm`（「翻译」，2026-12-19 晚重新美化，旧版是系统标题栏 + 原生 `TextBox`/`ComboBox`/`Button` 的朴素样式）：
  - 无边框圆角卡片窗：`FormBorderStyle.None`、600×540、最小 500×440、`CS_DROPSHADOW`、`KeyPreview`；`OnHandleCreated` 调 `TranslateDraw.TryRoundCorners`（DWM `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`），老系统失败退回 `Region` 圆角并随 `OnResize` 更新；`WndProc` 处理 `WM_NCHITTEST`，7px 边缘返回 `HTLEFT…HTBOTTOMRIGHT` 可拉伸；顶栏空白处 `ReleaseCapture` + `SendMessage(WM_NCLBUTTONDOWN, HTCAPTION)` 拖动整窗。`Esc` 关闭、`Ctrl+Enter` 翻译。
  - 布局：`TableLayoutPanel` 根（底色 `#F2F4F8`，内边距 20/6/20/16），行依次为 `HeaderBar`(54)、工具栏（「译成」+ `TargetPicker` + 右侧灰字「Ctrl + Enter 翻译 · Esc 关闭」）、原文卡片(42%)、译文卡片(58%)、底部行(固定 46，错误提示两行时不再把卡片顶得跳动)。
  - 编辑器：两张 `CardPanel` 白底圆角卡片里各放一个无边框 `RichTextBox`（`ScrollBars = Vertical` 内容不超时不显示，`WordWrap`、`HideSelection=false`、`DetectUrls=false`、字体 `ContentFont` 10.5），卡片顶部左侧「原文」「译文」粗体灰标题、右侧小灰字元信息（原文 `N 字`、译文目标语言名）；空内容时在文本框上方叠一个占位 `Label`（「输入或粘贴要翻译的文字…」/「译文会显示在这里」，点它聚焦文本框；输入框聚焦且有字时隐藏、清空后失焦恢复；`RichTextBox` 会盖住叠放控件，`DrawToBitmap` 截不到占位字但真机正常）。
  - 自定义控件都在 `Translate/TranslateControls.cs`：`TranslateDraw`（DWM 圆角、拖动、`RoundedRect`、GDI+ `Typographic` 测量/绘制，`TextRenderingHint.ClearTypeGridFit`）；`RoundedButton`（主按钮蓝底白字 / 次按钮白底细边，悬停/按下/禁用/焦点框，`MinWidth` + 按文字自适应宽度，Enter/Space 可触发）；`CardPanel`（圆角 10px 白卡片 + 1px `#E3E7EE` 边，`Padding 12,8,8,8`）；`HeaderBar`（30×30 蓝色圆角「译」徽标 + 标题「翻译」+ 副标题「豆包翻译」+ 右上角 30×30 关闭叉，悬停底色，按下关闭或拖动）；`TargetPicker`（圆角白底下拉选择器，聚焦橙色边，右侧下箭头；`SetItems`/`SelectedIndex`/`SelectedCode`/`SelectedIndexChanged`）；`LanguagePopup`（owned 无边框圆角小浮层，宽 ≥260、最多 10 行 ×32px，越界自动翻到锚点上方并夹在工作区内；`OwnerDrawFixed` `ListBox`：选中行淡蓝底 `#EAF2FD` + 蓝字 + 蓝色对勾；点击/Enter 提交，Esc 或 `OnDeactivate` 关闭，关闭后焦点还给选择器；`_popupClosedAt` 250ms 防抖避免「点选择器关浮层又立刻重开」）。
  - 底部状态行：`_status` 左对齐单行状态，颜色按 `StatusKind`（Hint 灰 / Busy 蓝 / Ok 绿 / Error 红），长错误自动折两行（如缺 Key 提示）；右侧按钮自左向右「翻译」（主按钮）、「复制译文」、「关闭」（次按钮，FlowLayoutPanel RTL 排列），`Margin 8` 间距。
  - 状态流转：空输入提示「先输入要翻译的文字」；`TranslateAsync` 取消旧 `_pending`、禁用翻译/复制、清空译文和元信息、状态「正在翻译…」（蓝）；`_translate` 委托签名带 `IProgress<string>`，`Progress<string>`（需 WinForms 消息循环把回调派回 UI 线程）核查 `ReferenceEquals(_pending, cts)` 后把增量接进 `partial` 实时写进译文框，首批增量到达把状态切「正在译出…」；完成后用 `outcome.Translation` 收尾，写目标语言名，状态「已译成{DisplayName}」（绿），启用复制；出错清空译文/元信息并显示红字；`_copy` 成功复制后显示「已复制」1.5 s；关窗取消进行中请求。连续点翻译时旧请求被取消且靠 `ReferenceEquals(_pending, cts)` 防止旧结果盖新结果。
  - **单窗验证**：`ShowWindow()` 只在 `_window` 为空或已释放时 `new TranslateForm`，否则 `Present` 复用并抢前台；探针用真实 `TranslationManager.ShowWindow()` 连按多次确认全程只有 1 个顶层可见窗口、旧窗被复用，老版本 1.1.23 也没有别处实例化 `TranslateForm`（用户反馈的「弹出两个窗口」在现有代码路径复现不出来，若真机仍见两台先查是否同时跑了两个 BobIme 进程）。
  - 翻译窗口**不在**钩子放行名单里，里面照常用本机输入法打字（`Program.OnForegroundChanged` 对自家进程窗口会跳过按程序定档）。
- **界面配色和字体** `TranslateUi`：浅灰蓝底 `WindowColor #F2F4F8`、字色 `#1F1F1F`、提示灰 `#6E7681`、占位灰 `#98A2B3`、错红 `#B42318`、对绿 `#107C10`、强调蓝 `#0F6CBD`（悬停 `#0C5AA0` / 按下 `#0A4A85`）、卡片边 `#E3E7EE`、控件边 `#D8DEE7`；
  字体 Microsoft YaHei UI：正文 9.75、粗体 9.75、内容 10.5、标题 12 粗、小字 8.5、徽标 9 粗。旧 `PanelColor` / `Box` / `SectionLabel` 已删；`CopyText(TextBoxBase output, Control button, Timer timer)` 统一剪贴板和「已复制」反馈（剪贴板被占返回 false）。覆盖层复制失败小条/提示条仍复用 9.75pt 正文字体。
- **缺凭据**：`TranslationManager.MissingCredentialNotice()` 按当前引擎和文本服务返回提示：豆包是 `MissingKeyNotice`「还没填豆包翻译（火山方舟）的 API Key：托盘右键 → 设置… →「翻译」页填写」；本机 OCR 引擎交给 `TextTranslateRouter.MissingCredentialNotice`：微软缺 Key / 区域分别是 `MicrosoftTranslateClient.KeyNotice` / `RegionNotice`，讯飞三样缺任一项是 `XfyunTranslateClient.MissingCredentialNotice`，必应网页翻译免 Key 返回空串。
  截图翻译用提示条显示它（锚在鼠标旁），翻译窗口在状态行里显示它（`TranslateWithKeyAsync` 抛 `TranslateException("", missing)`）。
- **凭证与日志**：`Translate/TranslateCredential.cs` → `%APPDATA%\BobIme\translate-key.txt`（豆包，纯文本一行）；`MicrosoftTranslateCredential.cs` → `translate-ms.txt`（JSON：camelCase 的 `key`、`region`）；`XfyunTranslateCredential.cs` → `translate-xfyun.txt`（JSON：`appId`、`apiKey`、`apiSecret`）；`Translate/TranslateLog.cs` → 按天写到 `%APPDATA%\BobIme\translate-yyyy-MM-dd.log`（单日 256 KB 轮转同日期 `.old.log`，保留最近 7 天，旧固定名 `translate.log` 不再写）。
  它们和语音的凭证/日志共用 `CredentialFile` / `FileLog`，按天分文件与过期清理在 `FileLog.AppendDated`；凭据字段全空即删文件、坏 JSON 读成 Empty，都不在 `settings.json` 里，导出配置、恢复默认、安装包都带不走。
  日志埋点：启动版本行、框选尺寸与发给的模型名、截图翻译成功（尺寸、PNG 大小、块数、tokens、耗时、首字延迟）、返回 0 块、没有可画的（目标语言与逐块过滤原因：译文同原文/框尺寸）、结果层一次性显示时的实际字号与设定的最小字号、翻译窗口成功（目标语言、字数、tokens、耗时、首字延迟）、失败（HTTP 状态、业务码、流事件摘录/截断响应摘录 120 字）、异常、缺凭据；不记 Key 和图片字节，也不记微软 Key/区域、讯飞凭据和带签名的 URL（讯飞 `HttpRequestException`/`IOException` 日志先经 `XfyunTranslateClient.Redact` 把 `authorization=…` 抹成 `<hidden>`）。
- **托盘菜单**：「截图翻译」「翻译…」直接调 `BeginScreenshot` / `ShowWindow`；`Program.RefreshTranslateMenu()` 按 `_settings.TranslateEnabled` 设两项的 `Visible`（`SyncStatus` 里每次刷新），设置里没勾「启用翻译」时托盘菜单里不显示这两项；Key 没填的提示仍留着兜底。
- 单测在 `tests/BobIme.Core.Tests/TranslateTests.cs`（语言表与归一、自动目标与 `LooksChinese`、提示词、请求体（含 `max_tokens`/无 `response_format`/`stream`/`stream_options.include_usage`）、`ParseChatResponse` 成功/错误信封/畸形/空结果、`ParseStreamDelta`（内容/usage/finish_reason、纯 usage 空 choices、错误信封、畸形形状）、`ParseBlocks` 行格式（括号/逗号/空格/字高/闭括号后的 `[字高]`/坏行/夹坐标/大数字）与旧 JSON 兜底（围栏/闲话/裸数组/坏块/夹坐标/颜色）、`ParseColor`、错误码与 HTTP 状态翻译、`ParseTranslation`、
  `TranslateLayout` 的坐标换算/默认 10pt 与按 DPI 换算任意设定字号/最小字号夹回范围/整次框选合并成单块（按输出顺序拼译文、忽略原字号与颜色、无块返回 null）/`FitOverlayFontPt`（最小字号已放得下时向上找最大可放整数磅值且可超 72pt、最小字号仍溢出回最小字号、实际折行测量）/结果层整选区自动字号（按返回字数放大填满选区并超过旧上限 72pt 不封顶、缩到最小字号仍溢出才滚动、最小字号夹 6–72、矮框保持最小字号不滚、通用多块按行高撑框/右扩）/结果层等待态（整窗填采样背景色、中央有等待环像素、两帧之间有旋转变化、`UpdateDrawable` 原地退出等待态并停表、`ownsCrop: false` 时关窗不释放裁图）/等待态状态文字（新阶段停留 `WaitingStatusDelayMs` 后才在环下方出现、更早的帧该区域为空、字数隔 `WaitingCountUpdateMs` 才刷新、被下一阶段立即顶替的转瞬阶段始终不显示）/结果层右上角画复制/关闭图标且不再有底部提示药丸/`ShowError` 在块内显示错误（停等待环、红字、保留关闭图标）/可画判定与逐块不可画原因/重复块合并/框内主色（含彩边干扰用例）/`ContrastColor`/`WrapAtFont`（按给定字号折行、溢出判定）/`WidthToFitAtFont`（仅在不滚动时右扩、放不下/满分宽仍溢出/无更宽空间返回 null）/`WrapLines`（含按行收窄宽度避让右上角图标）/`BlockAt`、结果层重排（等值块复用 `DrawnBlock`、背景采样缓存且单块长译文重排复用首次整块取色、新增块挡住旧右扩块时只重排受影响旧块、整表重建按忽略译文的块键保留滚动位置、单块译文增长保留滚动位置）、凭证文件、日志追加/轮转/按天分文件与过期清理、设置默认值/往返/手改容错/冲突/克隆/导入标记、快捷键分发与连发去重）；真实豆包请求、覆盖层和提示条的实际外观靠临时探针验证，不在单测里跑（探针还核了药丸浅色外观、失焦关闭行为：已激活的覆盖层在另一窗口激活后 `FormClosed`、`UpdateDrawable` 重排块数从 1 变 3、滚动块保字号+滚动条+滚轮/拖动/更新后保留位置、有右向空位的窄块优先右扩不滚动）。
- **游戏窗口实测（2026-12-19 晚，魔兽世界 `Wow.exe` 窗口化全屏 5076×1392，英文界面）**：产品自己的 `CaptureVirtualScreen`（GDI `CopyFromScreen`）能拍到游戏画面（不是黑屏）；地图与任务日志窗口 1170×610 回 21–22 块约 11–13 s、任务面板 380×610 回 17–18 块约 10–11 s、聊天窗 1020×155 回 7 块约 6.8 s。这轮暴露并修掉的代码问题：框外采样被紧贴的相邻行/深色分隔条污染（`SampleBackground` 改为框内采样，后又改为主色簇众数）、`ContrastColor` 在金黄色羊皮纸上选白字（改 WCAG 相对亮度）、`464 11 569 39 [17] 译文` 这种字高单独括起来的行正则解析错（改正则→手写扫描）、同段又被单独重报一遍叠画（`Drawable` 合并重复块）。**试过但没采用的提示词改动**：加「同一段文字只输出一项…」和「框要完整包住原文…四周各留出一点余量」句子后，同一张地图窗口截图里框的宽度没有稳定改善，还引入新问题——模型把相邻的「返回」按钮译文拼进面包屑（`银月城  返回`）、把 `(Optional)` 和第二行合并后框只盖第一行；所以 `BuildScreenshotPrompt` 维持原样。**仍是模型侧局限**（客户端兜不住，记着别当成回归）：框偏紧时原文词尾漏出（`ck:`、`receive:`）、纯色补丁盖在渐变/纹理羊皮纸和红色按钮上有可见色差、地图上的地名大多被模型跳过、同一术语两次运行译名不一致（全识典册/全卷典籍、玩家坐标/玩家位置、放弃任务/放弃）、偶尔把相邻按钮拼进一项。
- **截图翻译结果层（2026-12-19 中文→英文 370×280 实测截图）**：暴露三个渲染问题——原框按中文宽度给英文，长译文被缩到 6.5px 且 `Fits=false` 仍靠 clip 画成半截字、同行多个块字号不一致；顶部居中提示药丸压住标题中段；`SampleBackground` 的每通道中位数把纯白底采成淡粉/淡绿补丁。修法：`FitWithinWidth` 在有空间时向右扩宽到保住统一字号（同时用块框和背景像素扫描挡住真正的内容，放过 ≤8px 标点残影）、`Fits=false` 的块跳过不画（后改为不缩字+滚动条，见下条）、提示药丸在上/下两侧按与文字块的总重叠面积自动选边、背景采样改主色簇众数。离屏渲染探针（370×280 合成页）复核：药丸落底不压字、各行统一 9.5px 单行、第二行右侧残留标点被覆盖、纯白底无补丁。
- **用户五项反馈（2026-12-19 晚）**：①提示条压字 → 药丸上/下按重叠面积选边；②字号忽大忽小/太小 → `FitWithinWidth` 右扩、跳不可放块、主色簇采样；③中译英慢 → 文字与截图两路都改 SSE 流式（首字即显示/首块即上屏），日志补 `首字 ms` 和 usage；④黑底白字条 → 药丸/出错 toast/提示条/框选提示全改浅色半透明白底深字（出错淡红），提示条圆角裁 `Region`；⑤结果层关不掉 → `OnDeactivate` 失焦即关（`_activated` 防误关），关掉时取消流式后半段。探针核过：浅色药丸截图清晰、已激活覆盖层在别的窗口激活后关闭、`UpdateDrawable` 1→3 块，方舟实连流式首字 ~1.2–1.5 s / 总 ~1.6–2.8 s、tokens 正常。
- **用户追加反馈（2026-12-19 晚）：放不下别缩字，加滚动条**——删掉 `FitText`/`FitWithinWidth`/`MaxLines*` 缩字逻辑与跳过块，改 `WrapAtFont` 保起始字号折行 + `WidthToFitAtFont` 仅在能避免滚动时右扩 + 块内竖向滚动条（滚轮/拖滑块/点轨道）。块太小时不再挤没或缩小，保持原字号滚动查看；单行略超框高不滚、顶对齐。离屏探针：160×40 小块 9 行译文保持 23.5px 字号+滚动条，滚轮 -120 偏移 0→89.5、拖到底到 228.6、`UpdateDrawable` 后滚动位置保留，宽度 90px 但有右向空位的块右扩到 404.6px 单行、不出现滚动条。
- **用户反馈（2026-12-19 晚）：译文统一字号 9pt**——原来按模型估的原文 `font_size_px` 给每块算 `StartFontPx`，同一屏大标题能画到几十 px、正文十几 px，忽大忽小；现改为所有块统一 `OverlayFontPt = 9`（按屏幕 DPI 换成像素字体），忽略原文字号和模型 `font_size_px`，并去掉按估算字号过滤小字块（只留译文同原文 / 框 <4px 两条过滤）；小字原框装不下一行时用 `GrowToMinHeight` 撑到行高。粗体仍按模型 `bold` 区分字重。
- **用户反馈（2026-12-19 晚）：截图译文默认字号 9pt → 12pt**——9pt 太小。默认 12pt，只有原框高度连一行 12pt 都放不下才回退 9pt；滚动条只处理译文溢出，和字号选择无关（不是"9pt 能单屏放下就缩 9pt"）。排版顺序：框矮于一行先撑高，溢出再右扩成不滚动单行，仍溢出且多行加滚动条；溢出与否不改字号。字体按（粗体, 12pt/9pt）缓存，短框撑高到当前字号行高。
- **用户反馈（2026-12-19 晚）：每次截图翻译只用一个区块、统一 10pt**——他截图指出此前按模型返回的每一行/每一段各画一块，每块各自选字号（12pt/9pt 回退）和滚动条，不是他要的。改为：模型仍按行/段识别翻译，客户端 `TranslateLayout.SingleBlock` 把全部可画块译文按顺序用换行拼成覆盖整次框选（`0,0,1000,1000`）的唯一区块；结果层只画这一块，背景/前景只按整块采样一次（`StyleKey` 忽略译文，流式更新复用首次取色），字号固定 `OverlayFontPt = 10`（删掉 `OverlayFallbackFontPt/Px` 和 `_fallbackFontPx`，不再有 9/12pt 回退），译文从整块左上角顶对齐，溢出用这一块的一条滚动条；流式译文增长时滚动位置按 `ScrollKey`（忽略译文）保留；点选区任意处复制整块译文。说明文案/README/docs 同步。
- **用户需求（2026-12-19 晚）：截图翻译字号允许自行设定**——原来固定 10pt，设置 →「翻译」页新增「截图翻译字号」数字框（`NumericUpDown`，6–72pt、步进 1、单位 pt，默认 10），文本为 `translateOverlayFontPt`，随 `AppSettings` 读写/克隆/导出导入/恢复默认/越界夹回；`TranslationManager.Configure` 取 `ClampOverlayFontPt` 存 `_overlayFontPt` 并传给 `TranslateOverlayForm`（日志行也记字号），保存后下次截图生效；整选区单块、统一字号、背景/前景只采一次、滚动条/顶对齐等其余行为不变。
- **用户反馈（2026-12-19 晚）：翻译窗口美化 + 文本翻译慢 + 快捷键弹出两个窗口**——翻译窗口按上条重做无边框卡片式界面（探针离屏截图核过 idle/输入/流式/完成/错误/语言浮层与 7px 拉伸命中测试，真实屏幕抓图核过占位字显示）；文本翻译慢拆解见上（模型首字延迟为主，已发布 1.1.23 非流式空等完整句；本地已 SSE 流式且 `TextModel` 换 mini，实测首字/整句约减半）；「两个窗口」用真实 `TranslationManager.ShowWindow()` 探针连续触发只有 1 个 `TranslateForm`，复用逻辑正常，现有代码路径无法复现。
- **用户反馈（2026-12-19 晚）：快捷键 Alt+D 在记事本里像只按了 Alt**——原因是物理 Alt 先漏给目标程序、钩子只吞了 D，目标看见孤立 Alt 就进菜单模式。改为钩子按需先扣物理 Alt，命中快捷键时目标零消息、未命中/裸 Alt/Alt+mouse 在放行前用带标记的 `SendInput` 补回 Alt，`Alt+Shift`、`Alt+Tab`、`Alt+F4`、菜单助记符保持原样；同时补上 `AltDown` 从修饰键账本推导，修掉 Ctrl 按着时 `LLKHF_ALTDOWN` 缺失导致 `Ctrl+Alt+…` 组合判不中的洞。设置录入框真实 `SendInput` Alt+D 探针验过：录入 `KeyBinding` 为 `Token=alt+d`、`IsPlainAltCombo=True`，点保存后 `Settings.TranslateScreenshotKey.Token=alt+d`；本机 `%APPDATA%\BobIme\settings.json` 里此前仍是默认 `ctrl+alt+a/t`，需在设置里录入 Alt+D 并点保存（或改配置后重启）。详见「钩子与注入事件」。

- **用户反馈（2026-12-19 晚）：截图翻译等整段译完再一次性显示 + 自动适配字号**——原来截图结果层靠 SSE 逐块回调边到边画，且字号固定用设定值（放不下就滚动）；用户要「可以等整个翻译完成之后再一次性显示，不需要逐行显示」，并要把字号按整块版面自动缩放到能放下。改法：调度层不再给 `TranslateScreenshotAsync` 传 `onPartial`、删掉客户端按块回调与 `BlockLineStream`，期间只显示「正在翻译…」提示条，整段回复解析完才 `SingleBlock` 合成唯一区块并 `new TranslateOverlayForm(...)` 一次性显示；结果层对铺满选区的这一块（`fillsSelection`）在设定字号上限内用实际 `WrapAtFont` 折行调 `TranslateLayout.FitOverlayFontPt` 二分选能完整放下且不超过上限的最大整数字号（最小 6pt），到 6pt 仍溢出才用 6pt + 滚动条；`_overlayFontPt`/`_overlayFontPx` 仍是设定上限（`_dpiY` 另存），实际字号记在 `_fittedFontPt`（`FittedFontPt`）并写入日志；`UpdateDrawable` 增量重排实现保留并单测覆盖但当前调度不再调用。设置页说明/InfoPages/README/docs 同步。

- **用户反馈（2026-12-19 晚）：等待阶段原地清空选区铺背景色+旋转等待图案，替代白色「正在翻译…」提示条**——原先模型返回前只弹一个白色提示条「正在翻译…」，框选区还留着原文。改为框选结束后立刻用同一个 `TranslateOverlayForm` 的等待态铺满选区：整张裁图采一次主色背景填满（`SampleBackground` 加 `LockBits` 快速路径，3000×1500 约 27 ms），中央画前景色旋转等待环（底环 α42 + 250° 圆弧 α235 圆头，30 ms 定时按经过秒数×360° 旋转），`OnShown` 抢焦点，Esc/右键/失焦关闭并取消这次请求；模型整段返回后在同一窗口原地 `UpdateDrawable([single])` 切成译文，等待环停掉、不闪回原文，背景/前景沿用首次采样缓存；没有可翻文字/出错当时仍用原提示条（下一轮改为块内 `ShowError`，提示条只剩缺 Key/截屏失败）。「正在翻译…」提示条退出截图翻译等待流程。裁图在等待阶段由调度层暂管（`ownsCrop: false`），切成译文时 `TakeCropOwnership()` 移交，避免用户中途关窗释放位图而请求线程仍在读。离屏探针核过：等待帧角落像素 `FFC8B48C` 与采样背景一致、中央 570 个非背景像素、150 ms 两帧间 292 像素变化（在转）；`UpdateDrawable` 后 `waiting=False`、`fitted=10pt`、背景保持羊皮纸色并画出译文。682 测试通过（新增等待态外观/动画/切换与裁图所有权两条单测）。

- **用户反馈（2026-12-19 晚）：去掉底部提示药丸和「复制全部」，右上角加复制/关闭图标，错误直接显示在块内**——原来结果层底部画一条提示药丸（「点击复制译文　Esc / 右键关闭」，复制后换「已复制：…」）和「复制全部」，用户说这些提示都不需要：既然是一个方块，就在方块右上角放复制、关闭两个图标，点图标复制或关闭；Esc、右键、点选区外空白处关闭仍照旧；翻译过程中任何错误（无文字、限流、Key 无效、意外异常）都直接在这个方块里显示文字，不再另弹提示条。改法：删掉 `DrawPills`/`LayoutPills`/`OverlapArea`/`DrawPill`/`ShowToast` 与 `HintText`/`CopyAllText` 等药丸状态，`TranslateOverlayForm` 新增 `IconsFor`/`DrawIcons`/`DrawIconButton`/`DrawCopyGlyph`/`DrawCloseGlyph`/`DrawCheckGlyph`/`InvalidateIcons`、悬停 `_hoverCopy`/`_hoverClose` 与 `OnMouseLeave`；复制成功 `_copyDone` 亮对勾 1.5 s（`_feedbackTimer` 共用，原 `_toastTimer` 更名），剪贴板占用 `_copyError` 在块内底部显示 2.2 s 淡红小条；`OnMouseDown` 先判关闭图标再判复制图标（优先于滚动条和点文字），`Ctrl+C` 同复制图标，等待态/错误态忽略复制；`OnKeyDown` 的 `Ctrl+C` 只在正常结果态生效。新增 `ShowError(message)`：停等待环/停表、清 `_drawable`/`_drawn`、`PrepareErrorLayout` 在内容区（右缘避开关闭图标）里用 `[6, max(设定字号, 12)]` 自动选字号折行、按背景亮度选 `ErrorColor`/`ErrorTextOnDark` 红字，`DrawError` 填采样背景后画错误文字，右上角只画关闭图标，溢出可滚轮；错误态不读 `_crop`，调度层 `finally` 照常释放。`TranslationManager.RunScreenshotTranslationAsync` 的无文字、`TranslateException`、其他异常全部改调 `ShowOverlayError`（等待层在就 `overlay.ShowError`，仅 `overlay is null` 构造前失败才退回提示条；其他异常保留「翻译失败：」前缀并记日志）。结果层顶部几行经 `TranslateLayout.WrapAtFont/WrapLines` 新增的可选 `widthForLine` 回调按 `IconAvoidingWidths` 收窄避让图标区（最多收窄 45% 框宽，前 `ceil((边距+按钮+间隙)/行高)` 行），往下用全宽；`FitSelectionFontPt` 与滚动重排同步带避让宽度。离屏探针（420×200 羊皮纸、420×200 深底、180×80 小块）核过：结果图文字行避让图标、悬停复制加深、点击复制 `_copyDone=True` 且剪贴板文本一致、点击关闭 `IsDisposed=True`；浅底错误红字 `#B42318`、深底错误浅红 `#FF9E96`、字均正常折行；**685 测试通过**（新增 `WrapLines_CanUseNarrowerWidthsForLeadingLinesToAvoidTopRightIcons`、`Overlay_ResultDrawsCopyAndCloseIconsTopRightAndNoHintPill`、`Overlay_ShowErrorDisplaysMessageInsideBlockInsteadOfNotice`）。说明文案（README、设置页「翻译」、InfoPages「翻译」）同步去掉「复制全部」与已复制提示的说法。

- **用户反馈（2026-12-19 晚）：等待时给阶段状态提示，转瞬即逝的不显示**——用户先问等待时除了动画能否提示 API 是否响应/返回了多少数据，随后要求接入状态提示但省略很快变掉的阶段。改法：`DoubaoTranslateClient` 新增 `TranslateWaitPhase`/`TranslateWaitProgress` 和 `TranslateScreenshotAsync(..., progress)`，发请求前报 `WaitingResponse`、每个 SSE 非空 delta 累计字符数报 `Receiving`；`TranslationManager` 用 `_post` 派回界面线程并核对当前等待层后调 `overlay.SetWaitingProgress`；`TranslateOverlayForm` 用停留阈值 `WaitingStatusDelayMs = 400` ms 才显示新阶段（更快被顶替的阶段不出现）、`WaitingCountUpdateMs = 500` ms 限频刷新已收字数，等待环下方居中画一行状态（已发送，等待豆包响应… / 豆包已响应，正在接收译文（已收到 N 字）…），块太矮隐藏、太窄省略号截断；`UpdateDrawable`/`ShowError` 清空状态文字。离屏探针（420×200 羊皮纸/深底、160×200 窄块、180×80 小块、早期帧）核过：转瞬阶段无字、稳定阶段正常显示、窄块截断、小块隐藏、深底用浅色。**687 测试通过**（新增 `Overlay_WaitingStatusShowsOnlyStableStagesAndThrottlesCountUpdates`、`Overlay_WaitingStatusSkipsStageReplacedBeforeItCanSettle`）。说明文案（README、设置页「翻译」、InfoPages「翻译」）同步补充。

- **用户反馈（2026-12-19 深夜）：设置项改为最小字号，结果层按字数放大填满选区、上不封顶**——此前把「截图翻译字号」当最大字号用，结果层只在 `[6, 设定值]` 里缩小选字号；用户指出逻辑反了：设置应是**最小字号**，截图翻译后按返回的字符数自动选能填满整个方块的最大字号（上不封顶），只有方块太小、字号已缩到设定最小字号还放不下时才开始放滚动条。改法：`TranslateLayout.FitOverlayFontPt(minFontPt, overflowsAtPt)` 改为以最小字号为下限向上找最大不溢出整数磅值（先 2 倍指数探测再二分，保护上限 2048pt），最小字号本身溢出就返回最小字号由结果层滚动；设置范围仍 6–72、默认 10 不变（`AppSettings.TranslateOverlayFontPt` / JSON 键 `translateOverlayFontPt` 不变），设置页标签改为「最小字号」，说明/README/InfoPages/日志「最小字号」同步；错误提示仍不随译文放大（以 max(最小字号, 12) 为上限，放不下往下缩到 6pt）。单测同步改为新语义（放大超 72pt、最小字号仍溢出回最小字号并滚动、最小字号夹取、矮框不滚、长译文重排仍保滚动位置）。

- **用户反馈（2026-12-19 深夜）：按 Alt+D 截图翻译没反应，得先按一次 Alt+E 弹出翻译窗口，再按 Alt+D 才有反应**——查下来是快捷键的「按住连发不重复」记号被一次丢失的 keyup 赖住了：命中 Alt+D 时钩子把 D 记进 `_swallowed`、调度层 `TranslationManager._heldVk = D`，之后 D 的抬起没传到钩子（回调超 `LowLevelHooksTimeout` 被系统跳过——首次截图截 5120×1440 整屏 + 建框选层最慢，或锁屏/UAC 换桌面），再按 Alt+D 时钩子按 `_swallowed.Contains(D)` 直接吞掉（不调 `OnKeyDown`），就算进去了也被 `_heldVk == key.Vk` 跳过，表现就是吞了但没反应；按 Alt+E 命中另一个快捷键会把 `_heldVk` 改成 E、它的抬起又把记号清零，于是 Alt+D 恢复。修法：钩子 `_swallowedAt` 与调度层 `_heldDownAt` 加同一口径的 1.5 s 时间兜底（超过自动连发上限的同键 keydown 当新按下，见「钩子与注入事件·抬起丢了不赖死」），两处都有单测（新 3 条，**690 测试通过**）。另核了本机 `%APPDATA%\BobIme\settings.json`（mtime 08:27:37）里仍是 `ctrl+alt+a`/`ctrl+alt+t`，此后没有成功保存过设置，日志里 21:33 之后也没有翻译窗口/覆盖层成为前台的记录——本机跑的是 1.1.28、内存里的快捷键不是 Alt+D/Alt+E，这条反馈应来自另一台电脑（或那台的设置里另配了 Alt+D/Alt+E）。

- **用户反馈（2026-12-19 深夜 23:47）：切换回 Qoder 的界面，输入框没办法输入中文，只能打英文字，怎么按 Shift 都没用**——查 `input-2026-12-19.log` 第 625–635 行：22:47:52 点任务栏把 Qoder CN 切回前台的那一瞬被 `IsUnseen` 判成「看不见，闸=隐藏前台」，Hidden 闸进去就再也没有前台事件来重判，接着 8 次 Shift 单敲全记「单敲切档被拦：闸=隐藏前台」、字母原样放走，正是「只能打英文」；23:09:56 才被一次前台变化重判回组码。修法：日志写明看不见的判据原因（最小化/不可见/被 DWM 隐藏/在屏幕外/过小/NOACTIVATE），敲键与单敲时在 Hidden 闸里重新看一眼真正的前台，看得见就当场重走换前台并照常处理这一键（`TryRecoverHiddenGate`），不再要切窗口才恢复；未提交未发版（与 Alt+D 修复同一批工作区改动），691 测试通过。详见「按程序定档·隐藏前台闸卡死」。查的时候（23:48）本机停在锁屏（LockApp，23:24:53 起）且桌面 40+ 分钟无输入，日志 23:46:35 后无新行，当时无法活体验证恢复路径；该反馈也可能来自另一台电脑。

- **新功能（2026-12-20）：可选第二翻译引擎——本机 OCR（PaddleOCR PP-OCRv6 中文小模型）+ 云端文本翻译（微软翻译 / 讯飞机器翻译（新）），豆包仍是默认、原路径不变**——用户原话「我不是要替代豆包，只是多一个可选项更好」，并选定「两家都接」（文本翻译可切换微软翻译 / 讯飞机器翻译（新））和「PaddleOCR PP-OCRv6（推荐）」。设置页加「翻译引擎」（豆包（火山方舟）/ 本机 OCR + 云端翻译）与「文本翻译」（微软翻译（Azure）/ 讯飞机器翻译（新））两个下拉；选豆包时界面与网络行为跟原来完全一样，选本机 OCR 时图片只在本机识别、只把认出的文字发给所选的文本翻译服务。细节：
  - **设置字段与凭据文件**：`AppSettings` 新增 `TranslateEngine { Doubao = 0, LocalOcr = 1 }`、`TranslateTextProvider { Microsoft = 0, Xfyun = 1 }`，按数字写进 settings.json（`translateEngine`/`translateTextProvider`，没加 JSON 枚举转换器），`Normalized()` 用 `Enum.IsDefined` 把越界值夹回默认，`Clone()` 一并复制；两个引擎和两家文本翻译的凭据都不进 settings.json，放在 `%APPDATA%\BobIme\`：`Translate/MicrosoftTranslateCredential.cs` → `translate-ms.txt`（JSON：`key`、`region`），`Translate/XfyunTranslateCredential.cs` → `translate-xfyun.txt`（JSON：`appId`、`apiKey`、`apiSecret`）；字段全空删文件、坏 JSON 读成 `Empty`、取值 `Trim`、`FilePath` 各是不同文件（与 `translate-key.txt`、`voice-key.txt`、`settings.json` 互不重叠）；`Program` 启动时 `Load` 后传进 `TranslationManager.Configure` 和 `SettingsForm`，保存时新旧记录不等才 `Save`，写失败弹框说明（同豆包 Key）。
  - **本机 OCR**：`src/BobIme.Shell/Translate/LocalOcrEngine.cs`，NuGet `Sdcb.SimdPaddleOCR` 3.0.0 + `Sdcb.SimdPaddleOCR.Models.ChineseV6Small` 1.0.0（纯 C#，模型内嵌在约 31 MB 的 `Sdcb.SimdPaddleOCR.Models.ChineseV6Small.dll` 里，publish 时自动拷出、没有散落模型文件；`installer/BobIme.iss` 用 `{PublishDir}\*` 递归收文件，安装包预计多 ~20 MB，未实建核对）。`SemaphoreSlim(1,1)` 串行，`PaddleOcrAll.LoadAsync(ChineseV6SmallModels.Default, null, ct)` 懒加载一次、进程内不释放；`Run` 用 `LockBits(Format32bppArgb)` 拷到 `byte[]` 以 `ImagePixelFormat.Bgra32` 调 `ocr.Run`，`Lines` 非空 `Text.Trim()` 用 `"\n"` 连接。探针实测：加载约 602 ms、首跑约 541 ms、热态约 31 ms/次，WS 约 248 MB，900×320 中英样图 CER 0.58%。`Translate/LocalOcrTranslateClient.cs` 先报 `Recognizing`，OCR 异常/认不出字折成中文 `TranslateException`，再把整段文字交给 `TextTranslateRouter`，结果按单块 `TranslateBlock(0, 0, 1000, 1000, recognized, outcome.Translation, null, 0f, false, null)` 返回，与豆包一样 `SingleBlock` 整选区一次显示。
  - **微软翻译**：`Translate/MicrosoftTranslateClient.cs`（Azure AI Translator v3）`POST https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=<code>`（不传 `from`，自动识别源语言）；头 `Ocp-Apim-Subscription-Key` + `Ocp-Apim-Subscription-Region`；体 `[{"Text":"…"}]`；回 `[{"translations":[{"text":"…","to":"zh-Hans"}]}]` 取第一条非空 `text.Trim()`。`MapLanguage`：32 种应用语言里 `zh`→`zh-Hans`、`tl`→`fil`，其余原样，`auto`/未知→null。`MaxChunkChars = 20000`，每块 30 s 超时（共享 `HttpClient` 无限超时 + 每块 linked CTS）；错误：400（`error.message` 截 160 字）、401/403/429/5xx 各有中文说法，`error` 对象保留 `code` 成 `TranslateException.Code`，空/坏回复分别提示「返回了空结果」「返回了看不懂的响应」。缺 Key 或在 `MissingCredentialNotice` 里先拦，不发请求。
  - **讯飞机器翻译（新）**：`Translate/XfyunTranslateClient.cs`，`POST https://itrans.xf-yun.com/v1/its`。签名 `signature_origin = "host: itrans.xf-yun.com\ndate: {date}\nPOST /v1/its HTTP/1.1"` → `HMAC-SHA256(apiSecret)` → base64；`authorization_origin = api_key="{apiKey}", algorithm="hmac-sha256", headers="host date request-line", signature="{sig}"` → base64；query `authorization=…&host=…&date=…` 全量 `Uri.EscapeDataString`（日期空格 `%20`、逗号 `%2C`，URL 里无空格；日期 `ddd, dd MMM yyyy HH:mm:ss 'GMT'` UTC，服务端容 ±5 分钟）。官方测试向量写进单测（`Xfyun_SignatureAndUrl_MatchOfficialTestVector`）。请求头 `Content-Type: application/json`、`Host`、`app_id`；体 `header{app_id,status:3}` + `parameter.its{from,to,result:{}}` + `payload.input_data{encoding:"utf8",status:3,text:base64(UTF-8)}`。回包 `header.code != 0` → `TranslateException(code, "讯飞机器翻译失败（错误码 N：…）")`（message 截 80 字）；否则 `payload.result.text` base64 → JSON `trans_result.dst`；坏回复/空结果中文提示同上。HTTP 错误里 401/403 含 `valid date` 提示本机时间偏差，429/5xx 同微软口径。**URL 里含 APIKey 的 base64**，日志和异常不记 URL，`Redact` 把 `authorization=…` 到空白/`"` 换成 `authorization=<hidden>`。`MaxChunkChars = 4500`（单次 ≤5000 字符且中文 ≤15000 UTF-8 字节）；支持 `cn` + 24 种外文（应用 32 种里 25 种），`pt,it,da,nb,fi,hr,zh-Hant` 7 种 `MapLanguage` 返回 null，设置保存时拦住，运行时报「不支持译成…请改用微软翻译」。**没有源语言自动识别**：`DetectSource` 按文字猜（汉字且无假名/谚文→cn；假名→ja；谚文→ko；西里尔看 і/ї/є/ґ/І/Ї/Є/Ґ→uk 否则 ru；阿拉伯→ar；泰→th；希伯来→he；天城文→hi；希腊→el；其余含拉丁→en，所以法语/德语等拉丁语系译中文会被当英语发）；`ResolvePair` 只允许中文↔外文（目标 cn 时源 cn 报「已经是简体中文」；外文译外文报「只能在中外文之间互译…请改用微软翻译」；源==目标报「看起来已经是…」）。
  - **切块与路由**：`Translate/TranslateChunks.cs` 的 `Split(text, maxChars)` → `(Parts, Joiner)`，短文本整块；按行分组、块间 `"\n"`（先把 CRLF/CR 归一为 LF）；任一行超长则按长度硬切、`Joiner=""`。`Translate/TextTranslateRouter.cs` 按 `TranslateTextProvider` 分发。`TranslationManager.Configure(settings, apiKey, microsoft = null, xfyun = null)`、`MissingCredentialNotice()` 按引擎和服务给缺项提示；截图翻译按 `_engine` 走豆包或 `LocalOcrTranslateClient`（`Task.Run` 内）；翻译窗口按 `_engine`：豆包走豆包，本机 OCR 引擎则只把文字交给路由器（窗口不做 OCR）。
  - **等待进度带服务名**：`TranslateWaitPhase { None = 0, Recognizing = 1, WaitingResponse = 2, Receiving = 3 }` 与 `TranslateWaitProgress(Phase, ReceivedChars, Service = null)` 挪到 `Translate/TranslateWait.cs` 共用；`TranslateOverlayForm` 新增 `_waitService`，`WaitingStatusText(phase, chars, service = "豆包")`：`Recognizing` 恒为「正在本机识别文字…」，`WaitingResponse`「已发送，等待{service}响应…」，`Receiving`「{service}已响应，正在接收译文…（已收到 N 字）」，豆包不传 Service 仍是豆包；微软/讯飞先报 `WaitingResponse`、每完成一块报 `Receiving`（累计译文字数）并 `progress?.Report((i > 0 ? joiner : "") + one)` 给翻译窗口拼增量。本机 OCR 先报 `Recognizing`。
  - **设置页与说明**：翻译页第一行「翻译 | 翻译引擎」，第二行「豆包翻译 | 本机 OCR 与文本翻译」两块并排，按引擎 `RefreshTranslateGate()` 启停各自控件；保存时按路线校验（豆包 Key、微软 Key+区域、讯飞三项齐全 + `MapLanguage(目标) != null` + 目标与原文不冲突由运行时 `ResolvePair` 报）；`README.md`、`InfoPages.cs` 同步改。新增 `tests/BobIme.Core.Tests/TranslateEngineTests.cs`（微软、讯飞签名/协议/语言/错误、路由、凭据文件、切块、设置、缺凭据提示、等待文案带服务名、本机 OCR 真跑模型识别现画「本机识别测试」+空白图返回空串），共 56 条，**764 测试全绿**。**未实测**：微软/讯飞真实 HTTP 调用（没有凭据，只验了签名向量、请求与回包形状、错误映射与缺凭据不发请求）、真机上设置页与截图翻译的外观/操作、`installer/build.sh` 实际出包与体积；留待填真凭据和发版时验证。
- **新功能（2026-12-20）：必应网页翻译（免 Key）作为第三种文本翻译接入，翻译引擎下拉拍平成四项**——用户要求「加上吧，做成第三个选项, 这个做第一个选项, 微软那个第二, 讯飞第三. 豆包第4. 这个4个选项已经够了。」：翻译页去掉独立「文本翻译」下拉，只留一个四选一的「翻译引擎」：必应网页翻译（免 Key）/ 微软翻译（Azure）/ 讯飞机器翻译（新）/ 豆包（火山方舟，仍为默认）；前三种都走本机 OCR + 云端文本翻译，截图路径不变（只把认出的文字发出去），翻译窗口直接发文字。细节：
  - **字段与兼容**：`TranslateTextProvider` 加 `Bing = 2`（`Microsoft = 0`、`Xfyun = 1` 不动，settings.json 里旧的 `translateTextProvider` 数字和默认值都不变）；`AppSettings.Normalized()` 的 `Enum.IsDefined` 夹回仍生效（越界值回 `Microsoft`）。设置页用私有枚举 `TranslateChoice { Bing, Microsoft, Xfyun, Doubao }` 做下拉项的 `Option.Value`，`ChoiceOf` / `ReadDraft` 做双向映射；选豆包时不改原 `TranslateTextProvider`，选前三种时统一写 `TranslateEngine.LocalOcr` + 对应 provider。
  - **协议（2026-12-19/20 实测）**：Edge 的 `https://edge.microsoft.com/translate/auth` 已 404（全球不可用，GitHub YiiGuxing/TranslationPlugin#6451 2026-08-04、bbs.pyvideotrans.com/show/6916），改用必应翻译网页自己的接口：先 `GET https://www.bing.com/translator`（浏览器 UA、带 CookieContainer 拿 cookie，约 634 KB），从 HTML 里用正则抠 `params_AbusePreventionHelper = [<key 毫秒时间戳>,"<token>",<ttl ms>]`（ttl 3,600,000 ms）和 `IG:"<32 位 hex>"`；再 `POST https://www.bing.com/ttranslatev3?isVertical=1&&IG=<IG>&IID=translator.5028`，必须带同一 cookie 罐 + `Referer: https://www.bing.com/translator` + `Origin: https://www.bing.com`（缺一就 401 `{"ShowCaptcha":false}`），表单体 `fromLang=auto-detect&text=…&to=…&token=…&key=…`。回包 `[{"translations":[{"text":"…","to":"zh-Hans"}],"detectedLanguage":{…}}]`；非法目标返回 HTTP 200 + `{"statusCode":400,"errorMessage":""}`；`to` 代码与必应页 `<option>` 一致：应用 32 种里 `zh`→`zh-Hans`、`tl`→`fil`、其余原样（实测 `zh-Hans/fil/nb/zh-Hant/hr/en` 可用，多行文本保留换行）；`fromLang` 固定 auto-detect（服务端自动识别）。
  - **客户端**：`src/BobIme.Shell/Translate/BingWebTranslateClient.cs`（`internal static`，LF、无 BOM），`Name = "必应网页翻译"`，`MaxChunkChars = 4500`，单块/取会话 30 s 超时（共享 `HttpClient` 无限超时 + 每块 linked CTS + `AutomaticDecompression.All`），UA Chrome/131 + `Accept-Language: zh-CN,zh;q=0.9,en;q=0.6`。会话缓存在静态 `_session`（`SemaphoreSlim(1,1)` 串行取、`Volatile.Read/Write`），过期时间 = 页面 ttl 减 60 s 缓冲（ttl ≤ 2 分钟时不减）；POST 返回 401 时 `Interlocked.CompareExchange` 作废该会话、重新 GET 页面取新 token 再试一次（`attempt == 0` 才重试）。`MapLanguage` 同微软（`zh`→`zh-Hans`、`tl`→`fil`，`NormalizeTarget` 为 auto/未知→null），`BuildTranslateUrl`、`BuildFields`、`ParsePage(html, now)`、`ParseResponse(json)` 全 `public` 可离线单测：数组里取第一段非空 `translations[].text.Trim()`，空数组/全空→「必应网页翻译返回了空结果」；根是对象且带数字 `statusCode` → `TranslateException(code, "必应网页翻译请求被拒绝（…）")`（`errorMessage` 1–160 字放括号里，否则「状态 N」）；`ShowCaptcha: true` → code `"captcha"`「必应网页翻译要求人机验证，暂时用不了，请过一会儿再试，或改用微软翻译、讯飞机器翻译」，`false` →「请求被拒…请改用微软翻译或讯飞机器翻译」；坏 JSON / 别的形状→「必应网页翻译返回了看不懂的响应」。HTTP 错误 `DescribeHttpError`：401/403「暂时不可用（请求被拒），请改用微软翻译或讯飞机器翻译」、429「请求太频繁了…」、5xx「服务繁忙（HTTP N）…」；超时/连不上/中断分别折成「必应网页翻译请求超时了，请检查网络后再试」「连不上必应网页翻译，请检查网络后再试」「翻译请求中断了，请检查网络后再试」。`TranslateTextAsync` 与微软同形：`ResolveTextTarget` → `MapLanguage` → `TranslateChunks.Split(text, 4500)` → 先报 `WaitingResponse`、逐块 POST、每块拼 `progress?.Report((i > 0 ? joiner : "") + one)` 并报 `Receiving(累计字数, Name)`；日志「翻译完成[scene]：必应网页翻译 target=…，N 字 → M 字，共 K 段，ms」，**不记 token、key、IG 和 Cookie**（日志只记 HTTP 状态、耗时和响应摘录）。这是必应网页的内部接口而非公开 API，页面改版时 `ParsePage` 报「必应翻译页改版了，请改用微软翻译或讯飞机器翻译」。
  - **路由与调度**：`TextTranslateRouter` 加 `ProviderName(provider)`、`MissingCredentialNotice(provider, microsoft, xfyun)`（Bing 返回 `""`），`TranslateAsync` 按 provider 分发 Bing / 微软 / 讯飞；`TranslationManager.MissingCredentialNotice()` 和日志里的服务名（`engineNote`、`LocalOcrTranslateClient` 的 `providerName`）都改走路由器，不再各自硬编码两家。
  - **设置页**：第一行「翻译 | 翻译引擎」，第二行「豆包翻译 | 微软翻译（Azure）」，第三行「讯飞机器翻译（新） | 必应网页翻译（免 Key）」（最后一块无输入框只有说明）；引擎下拉四项依次为必应网页翻译（免 Key）/ 微软翻译（Azure）/ 讯飞机器翻译（新）/ 豆包（火山方舟）；`RefreshTranslateGate()` 按 `TranslateChoice` 置灰（必应全灰）；保存校验的提示语改成「翻译引擎选了微软翻译（Azure）…」「翻译引擎选了讯飞机器翻译（新）…」，讯飞不支持的目标语言提示「请改用必应网页翻译或微软翻译…」；必应不查凭据。`InfoPages.cs` / `README.md` 同步改写。
  - **测试与实测**：`TranslateEngineTests.cs`（及类注释）新增必应离线用例（32 种语言映射 + auto/未知为 null、`ParsePage` 成功/有效期/改版报错、`BuildTranslateUrl`/`BuildFields`、`ParseResponse` 多行/空结果/坏形状/`statusCode`/`ShowCaptcha`、`DescribeHttpError`、路由 `ProviderName`/`MissingCredentialNotice`、设置里 `translateTextProvider: 2` 往返与手改归一、管理器的 Bing 缺凭据为空串），**784 测试全绿**。用临时 xunit 探针（已删）对真实必应跑通 `TranslateTextAsync`：中译英「今天天气很好，我们去公园散步吧。」→ 含 weather 的英文（16 字 → 64 字，首段含取页面会话 1475 ms）、英译中多行「Hello world.\nThis is a test.」→ 含「你好」且保留换行（915 ms，会话复用未重取页面）、「Good morning」→ 含「早」（767 ms，progress 增量和 WaitingResponse→Receiving 带服务名均断言通过），日志落 `translate-2026-12-20.log` 三条「翻译完成[探针]：必应网页翻译 …」。**未实测**：401 重取会话的真实触发路径（代码按上述逻辑写，未人为伪造过期会话）、真机上设置页新排版的外观与点击、必应要求验证码/限流时的实际提示路径（仅离线覆盖回包形状）。
- **讯飞凭据实测（2026-12-20）与业务错误透出修复**：用户提供真实讯飞应用凭据后，用临时 xunit 探针（已删，凭据只走环境变量、未写盘）直接调 `XfyunTranslateClient.TranslateTextAsync`：签名/鉴权通过（没有 401，也没有 10313 app_id 与 api_key 不匹配），但中译英、英译中多行、日译中三次都返回 **HTTP 500 + `{"header":{"code":11200,"message":"licc failed","sid":"…"}}`**——11200（no license）表示该应用没有可用授权/字符量（讯飞社区：创建应用后默认没有字符量，要先到机器翻译产品页领取免费包；`licc failed` 也会因语种参数把中文误写成 `zh` 触发，本客户端按文档用 `cn`）。由此发现并修掉一个真问题：讯飞的业务错误信封挂在 HTTP 500 上，原 `SendChunkAsync` 非 2xx 直接走 `DescribeHttpError(500)`，把 11200 误报成「服务繁忙（HTTP 500），请稍后再试」；现在非 2xx 先 `TryParseHeaderError(body, out code, out message)` 读 `header.code`，有业务错误码就用 `DescribeHeaderError(code, message)`（保留原错误码），不是信封才落回 `DescribeHttpError`。`DescribeHeaderError` 对 `11200 + licc failed` 给专门说法：「讯飞机器翻译没有可用授权或字符量（错误码 11200）：请确认应用已添加「机器翻译」服务，并到讯飞开放平台机器翻译产品页（www.xfyun.cn/services/xftrans）领取免费字符包（新用户 200 万字符，有效期一年）」，`ParseResponse` 共用它。新增 `Xfyun_ParseResponse_NoLicenseExplainsHowToClaimQuota`、`Xfyun_TryParseHeaderError_ReadsBusinessErrorEnvelopeOnly` 两条测试，**786 测试全绿**。**仍未实测**：领到字符量后的真实翻译回包（用户领完免费包后用同一探针复测）、微软真实 HTTP。设置页「讯飞机器翻译（新）」说明、`InfoPages.cs`、`README.md` 补了申请步骤（控制台 →「我的应用」→ 创建新应用 → 服务列表选「机器翻译」→「服务接口认证信息」复制 APPID/APIKey/APISecret；产品页领新用户礼包 200 万字符/一年）。
- **帮助页（2026-12-20）：翻译引擎凭据申请教程写进内嵌帮助文件，设置加一个「帮助」页签**——用户原话「把这个获取教程写在帮助文件里, 用户可以查看. 在设置里增加一个帮助tab页」。`docs/translate-credentials.md`（UTF-8、CRLF、受限 Markdown：`#`/`##`/`###` 标题、`- ` 项目、`1. ` 编号步骤、段间空行、正文里的 http(s) 网址）经 `BobIme.Shell.csproj` 的 `<EmbeddedResource LogicalName="BobIme.Shell.TranslateCredentials.md">` 内嵌进程序集（装好的机器上也有，不随安装目录散落文件）；`InfoPages.HelpDocument()` 用 `GetManifestResourceStream` + UTF-8 `StreamReader` 读出，`InfoPages.FillHelp(...)` 排版：`#`/`##` 用设置页小标题那档蓝字加粗、`###` 墨色加粗，`- ` 项目符号与 `1. ` 编号步骤用 `SelectionTabs` + `SelectionHangingIndent` 让折行对齐正文，空行保留成空一行；正文里的 `http://`/`https://` 网址挑出来按 `Fill` 那套 `Underline`（`SelectedRtf` 蓝字下划线）记区间，`Fill` 里原来的命中测试（`GetCharIndexFromPosition` + 手型光标 + `MouseClick`）提成 `AttachLinks` 两处共用。`SettingsForm` 在「翻译」与「说明」之间插入只读「帮助」页（`InfoTab("帮助", ...)`，九页：常规 / 候选 / 词序 / 按程序定档 / 语音 / 翻译 / 帮助 / 说明 / 关于；不进 `_pageGrids`，窗口大小不变），链接回调 `OnHelpLink` → `UpdateFlow.OpenInBrowser(this, url, "帮助")`。教程覆盖：讯飞机器翻译（新）（三项凭据在哪复制、控制台里「机器翻译」旧接口 `itrans.xfyun.cn/v2/its` 与「机器翻译（新）」`itrans.xf-yun.com/v1/its` 的区分、产品页领 200 万字符/一年免费包、11200/鉴权/时间偏差/语种限制/拉丁字母当英文等常见报错）、微软翻译（Azure）（需先注册订阅并验证支付方式；搜「翻译工具」创建单服务的 Translator 资源、定价层 F0 每个订阅只能建一个、不要选多服务；部署后「转到资源」→「资源管理」→「密钥和终结点」复制密钥 1，同一页「位置/区域」的英文名如 eastasia/southeastasia 填区域，不填终结点 URL 或中文；报错）、豆包（火山方舟）（两个模型 ID、API Key 管理、别拿语音 Key、报错）、必应网页翻译（免 Key）（内部接口、限流/验证码、图片只在本机识别）、凭据保存位置（`translate-key.txt` / `translate-ms.txt` / `translate-xfyun.txt`）。`InfoPages.Usage()`（分页改九页、托盘菜单行、新增「帮助」行、翻译段落加指引）、`README.md` 同步改。新增 `tests/BobIme.Core.Tests/InfoPagesTests.cs` 3 条：内嵌文档内容（讯飞各步/入口/错误码与其余引擎、凭据文件名）、`FillHelp` 排版（标题去掉 `#`、空行保留、项目符号与编号步骤前缀、网址点击回调命中、点普通文字不触发）、真建 `SettingsForm` 核对九页顺序与「帮助」只读富文本框里的内容，**789 测试全绿**。2026-12-20 按用户实际 Azure 门户流程改写微软申请步骤（先注册订阅并验证支付方式；顶部搜索「翻译工具」；单服务资源、定价层 F0、每个订阅只能建一个；部署后「转到资源」→「密钥和终结点」复制密钥 1，「位置/区域」填英文区域名），`docs/translate-credentials.md`、`SettingsForm` 微软说明、`InfoPages.Usage` 翻译引擎/翻译服务两行、`README.md` 同步；`InfoPagesTests` 的帮助文档断言补上「翻译工具」「密钥和终结点」「密钥 1」「位置/区域」「eastasia」等，测试数不变（789）。

- **翻译窗口多引擎对照（2026-12-20）：引擎从设置下拉改成窗口里一排并列复选框，多选并排显示多个结果框**——用户原话「不是下拉选择，是并列，给用户一个复选框，如果他觉得一种的翻译结果不满意，他可以选择一个复选，然后弹出另外一个框。还有最后几个筐并列，让他看看这些翻译软件之间的不同」。截图翻译不变，仍按设置里四选一的引擎。细节：
  - **共享换算**：`TranslateChoice { Bing, Microsoft, Xfyun, Doubao }` 与 `TranslateEngineChoices`（`All` 固定顺序带短名/全名、`ChoiceOf(settings)`/`ChoiceOf(engine, provider)`/`ProviderOf`/`CardTitle`）挪到 `Translate/TextTranslateRouter.cs`，`SettingsForm` 的「翻译引擎」下拉与 `TranslateForm` 的复选框共用（SettingsForm 原私有枚举与 `ChoiceOf` 删除，读配置↔控件仍走原来的数字字段映射）。
  - **调度**：`TranslationManager.ShowWindow()` 传 `TranslateEngineChoices.ChoiceOf(_engine, _textProvider)` 给 `new TranslateForm(...)`；旧 `TranslateWithKeyAsync` 换成 `TranslateWithChoiceAsync(choice, text, target, progress, ct)`，按 `choice` 逐次判缺凭据（豆包看 `_apiKey`，其余看 `TextTranslateRouter.MissingCredentialNotice(provider, _microsoft, _xfyun)`）再走 `DoubaoTranslateClient.TranslateTextAsync` 或 `TextTranslateRouter.TranslateAsync`，所以同一窗口里各引擎用各自的凭据与客户端。
  - **窗口布局**（`Translate/TranslateForm.cs`，重写）：工具栏两行（译成 + 语言下拉 + 快捷键提示；引擎 + `FlowLayoutPanel` 里 4 个原生 `CheckBox`：必应/微软/讯飞/豆包，初始勾选设置里的引擎）。原单个输出卡片换成 `_resultsHost` 面板 + 每个引擎一张 `EngineEntry` 结果卡（标题 `CardTitle`、右上角译成语言小字与卡片内「复制」小按钮——`RoundedButton.SurfaceColor` 新增让卡片里圆角外露底色为白；正文只读 `RichTextBox` 覆一层占位/「正在翻译…」提示 `Label`）；卡片在 `LayoutResults()` 里按固定顺序等宽并排（间距 8px），未勾选的卡片 `Visible=false`。`EnsureWidthForCards()` 在勾选数量变多时按 `40 + 数量×220 + (数量-1)×8` 自动加宽窗口（不超工作区，靠右时向左挪），取消勾选不缩回。默认 `ClientSize` 640×600；顶栏副标题由「豆包翻译」改为「多引擎翻译」；底部「复制译文」按钮去掉（改成每卡一个「复制」），底部只留状态行 +「关闭」「翻译」。0 个引擎勾选时结果区居中提示「勾选上方引擎后点「翻译」，可同时查看多家译文并对照」。
  - **交互**：勾选一个引擎 → 弹它的卡片（空输入显示占位）；输入非空则立刻用该引擎自动译一遍（`TranslateEntryAsync`，每卡独立 CTS、流式增量仍写进自己的 `RichTextBox`）。取消勾选 → 取消该卡在飞的请求、清空并收起卡片。点「翻译」/ Ctrl+Enter → 对所有勾着的引擎并行 `TranslateEntryAsync`（`Task.WhenAll`）；空输入提示「先输入要翻译的文字」，一个引擎都没勾提示「至少勾选一个翻译引擎」。错误（`TranslateException` 的 Message、其他异常「翻译失败：…」）红字显示在对应卡片里、清空语言标记并禁用该卡复制，日志带引擎名；底部状态汇总：有在飞 →「正在翻译…」/「正在翻译（N 个引擎）…」，全部成功「已译成{语言}」，有失败 →「翻译失败」或「N 个引擎翻译失败」（有成功也有失败时）。
  - **测试**：新增 `tests/BobIme.Core.Tests/TranslateCompareTests.cs`（5 条）——枚举换算与顺序、初始只勾设置引擎且只显一张卡（4 个复选框同父、非下拉）、勾微软自动翻译 + 两卡并排等宽 + 点翻译两引擎并行 + 勾第三个自动加宽 + 取消勾选收起并清空、单引擎报错只红在该卡且底部提示「1 个引擎翻译失败」、空输入/零勾选提示且不调翻译。临时离屏 `DrawToBitmap` 探针核过 1/2（含报错）/3/4/0 引擎五张图与窗口加宽（640→716→944），已删。README、本文件、`InfoPages` 的「翻译窗口」「翻译引擎」说明同步。

- **本机翻译接口（给 BkCAD 等本机软件调用）（2026-12-20）**：用户原话「在这个软件里面开放一个 API 接口，我做的另外一个软件，BkCAD。到时候需要接入这个接口直接运用它的翻译功能」。Bob 五笔进程内起一个只监听 `127.0.0.1` 的迷你 HTTP/1.1 JSON 服务，让同机其他软件（BkCAD 等）直接调用四种翻译引擎（必应 / 微软 / 讯飞 / 豆包，或由调用方指定某一种）。细节：
  - **服务端** `Translate/TranslateApiServer.cs`（`internal sealed`，约 600 行）：原生 `TcpListener(IPAddress.Loopback, port)`，不依赖 http.sys/URL ACL/防火墙/管理员权限，短连接（响应后 `Connection: close`），无第三方依赖。`JsonSerializerOptions` 用 camelCase、忽略 null、`UnsafeRelaxedJsonEscaping`（中文不转 `\uXXXX`）。读请求头超时 15 秒、请求体上限 2 MB；必须有 `Content-Length`（`Transfer-Encoding` 非 identity 或缺失/非法 → 411 `length_required`，超限 → 413 `payload_too_large`）；支持 `Expect: 100-continue`；容忍绝对 URI、尾斜杠、查询串。路由：`GET /v1/ping`（免令牌，返回 `{"ok":true,"app":"BobIme","version":<UpdateChecker.CurrentVersion()>,"api":1}`）；`GET /v1/engines`（默认引擎 `default`、`engines:[{id,name,available,reason?}]`、`targets:[{code,name}]` = auto + 32 种语言）；`POST /v1/translate`（`{text,target?,engine?}` → `{translation,target,engine,engineName}`，`target` 缺省/空串/`auto`，`engine` 缺省用设置里选中的引擎）；`POST /v1/translate/compare`（`{text,target?,engines?}` → `{results:[{engine,engineName,ok,translation?,target?,error?:{code,message}}]}`，缺省四种全译，按请求顺序去重返回，各引擎 `Task.WhenAll` 并行、失败互不影响：缺凭据 `engine_unavailable`、上游 `translate_failed`、其他 `internal_error`）。引擎 id 固定 `bing|microsoft|xfyun|doubao`（`TranslateEngineChoices.IdOf`/`TryParseId`，去空白不分大小写），`engines` 里 `name` 用全名（`FullName`，豆包为「豆包（火山方舟）」），译文返回里 `engineName` 用卡片标题 `CardTitle`（「豆包翻译」）。错误信封 `{"error":{"code","message"}}`，`message` 是可直接给用户看的中文；除 `/v1/ping` 外先验令牌再路由（未知路径无令牌 → 401，有令牌 → 404），方法不对 → 405 带 `Allow` 头；其余 400 `bad_request`/`invalid_text`/`invalid_target`/`invalid_engine`/`engine_unavailable`、401 `unauthorized`、500 `internal_error`、502 `translate_failed`。每个请求结束写一行 `TranslateLog`（方法、路径、状态码、耗时），翻译行只记引擎、语言、字数、耗时、结果码，不记原文译文。
  - **令牌** `Translate/TranslateApiToken.cs`：`%APPDATA%\BobIme\translate-api-token.txt`（经 `CredentialFile.PathOf`/`Load`/`Save`），`LoadOrCreate` 已有非空内容就沿用，没有就用 `RandomNumberGenerator` 24 字节生成 48 位小写 hex 写入；请求头 `X-BobIme-Token` 或 `Authorization: Bearer <token>` 均可，比较用 `CryptographicOperations.FixedTimeEquals`。
  - **宿主** `Translate/TranslateApiHost.cs`：由 `Program.ImeApplicationContext` 持有（不放 `TranslationManager`，这样单测里 `new TranslationManager()` 不会去绑真实端口或生成真实令牌文件），构造时注入 `() => _translate.DefaultChoice`、`choice => _translate.MissingCredentialNoticeFor(choice)`、`(choice, text, target, ct) => _translate.TranslateForApiAsync(choice, text, target, ct)`（可选 `loadToken` 供测试）。`Configure(enabled, port)`：`!enabled` → 停服务清 `Notice`；端口没变且在跑 → 空操作（不重读令牌）；端口变了 → 重启；启动失败（`SocketException`/`IOException`/`UnauthorizedAccessException`/`InvalidOperationException`/`ArgumentException`）记 `Notice`（`SocketException` 附「端口可能被别的程序占用」提示）并写日志，不抛。`Program` 构造函数和 `ApplySettings` 都调 `_translate.Configure(...)` 后调 `_translateApi.Configure(_settings.TranslateEnabled && _settings.TranslateApiEnabled, _settings.TranslateApiPort)`；`ShowSettings` 在 `ApplySettings()` 后若 `Notice` 非空用 `MessageBox` 提示；`Dispose` 里先 `_translateApi.Dispose()` 再 `_translate.Dispose()`。
  - **管理器** `TranslationManager`：新增 `DefaultChoice`、`MissingCredentialNoticeFor(choice)`（原 `MissingCredentialNotice()` 改为委托 `DefaultChoice`）、`TranslateForApiAsync(choice, text, target, ct)`（日志场景「翻译 API」）；原 `TranslateWithChoiceAsync` 体提成 `TranslateChoiceAsync(choice, text, target, scene, progress, ct)`，窗口场景「翻译窗口」。
  - **设置** `AppSettings`：`TranslateApiEnabled`（默认 true）、`TranslateApiPort`（默认 17628，范围 1024–65535，`Normalized()` 越界回默认），常量 `DefaultTranslateApiPort`/`MinTranslateApiPort`/`MaxTranslateApiPort`，JSON 键 `translateApiEnabled`/`translateApiPort`，`Clone` 拷贝、身份标记追加 `translateApiEnabled`。总开关是 `TranslateEnabled && TranslateApiEnabled`（翻译总开关没勾不监听）。`SettingsForm` 翻译页在「必应网页翻译（免 Key）」块之后加一块「本机接口（给 BkCAD 等本机软件调用）」：勾选框「开放本机翻译接口（只监听 127.0.0.1，供 BkCAD 等本机软件调用）」、一行「接口端口」`NumericUpDown` + 灰字范围提示、下方说明（四个端点、默认端口、令牌头、令牌文件路径、保存立即生效、完整文档在「帮助」页最后一节）；`RefreshTranslateGate` 顺带按 `_translateEnabled` / `_translateApiEnabled` 置灰，`WriteControls`/`ReadDraft` 读写。
  - **文档与帮助页**：新增 `docs/translate-api.md`（开启与令牌、基本约定、四个端点样例、状态码错误码一览、BkCAD 的 C# `HttpClient` 调用示例和接入注意），经 `BobIme.Shell.csproj` 的 `<EmbeddedResource LogicalName="BobIme.Shell.TranslateApi.md">` 内嵌；`InfoPages.HelpDocument()` 拼成 `translate-credentials.md + "\n\n" + translate-api.md`；`FillHelp` 新增三反引号围栏代码块渲染（围栏行本身不显示，代码行用 `Consolas` 等宽、保留缩进原样逐行加入，`using var mono = new Font("Consolas", body.SizeInPoints)`），`InfoPages.Usage()` 新增「本机接口」行、更新「翻译」「帮助」行。
  - **测试**：新增 `tests/BobIme.Core.Tests/TranslateApiTests.cs`（17 条）——ping 免令牌；令牌校验（两种头，未知路径 401/404）；`/v1/engines` 默认引擎、可用性与 33 个目标；`/v1/translate` 参数与缺省；缺凭据返回 400 `engine_unavailable` 且不调上游；上游 `TranslateException` → 502 `translate_failed`；非法请求 400/405；`/v1/translate/compare` 按请求顺序去重并隔离失败；裸 TCP 核 413/411（分块、缺长度）/400 畸形；`Dispose` 停监听；令牌生成与沿用；`TranslateApiHost.Configure` 起停与端口占用 `Notice`；令牌读取失败报 `Notice` 后恢复；管理器 `DefaultChoice`/按引擎缺凭据提示/`TranslateForApiAsync`；设置默认值/克隆/往返/归一；设置页控件 `WriteControls`/`ReadDraft`/翻译总开关门控（STA）；帮助文档含 API 指南且 `FillHelp` 正确渲染代码围栏（Consolas、无 ```、保留缩进）。全套 **811 测试全绿**。README 本文件同步。

## 退出这条路上谁在问

- 托盘菜单「退出」是这个进程平时唯一的收摊方式，另外两路是别的程序来问：**安装/升级时的重启管理器**
  （`CloseApplications=yes` 会请正在用着待换文件的程序退出）和**注销关机时的会话广播**。
  这两路都只挨个问**看得见的顶层窗口**，而常驻进程一个可见窗口都没有（候选窗、符号面板平时都藏着），
  于是没人答话：安装程序就停在「正在准备安装」那一页干等，看着像卡死。
- 1.1.7 之前那次查不出原因的「自己退出」是同一个洞的另一半：谁来发 `WM_CLOSE`，
  DefWindowProc 就顺手把 WinForms 的停车窗拆了，钩子回调接着往没了的句柄 `BeginInvoke`，
  `InvalidOperationException` 冲出钩子回调把整个进程带倒（WER 记 0xc000041d / CLR20r3）。
- 现在是 `Interop/QuitWatcher` 接这三声：`WM_CLOSE` 直接退，`WM_QUERYENDSESSION` 只回 TRUE
  （「我没存着没落盘的东西」，真退要等 `WM_ENDSESSION`，当场退会把别人家的关机一起搅了），
  `WM_ENDSESSION` 退。退的动作统一绕回消息循环去调 `ExitThread`，走的是和托盘「退出」同一条拆卸路，
  钩子卸掉、托盘图标跟着进程消失——强杀会留一个点不动的幽灵图标。
- 这扇窗口得带 `WS_VISIBLE`，尺寸 0、坐标偏到 -32000、再挂 `WS_EX_TOOLWINDOW`：
  实测不带 `WS_VISIBLE` 的窗口根本不在 taskkill 和重启管理器的名单上（`taskkill /im` 回 0 说「已发送」，进程照旧活着）。
  所以「看得见」只是进名册，不等于上屏。
- `Post` 那层两种异常都得咽：`ObjectDisposedException`（Dispose 过）和 `InvalidOperationException`（只是句柄没了）。
  少咽后一种，退出途中丢的那一次就变成一次崩溃。

## 跑

```
dotnet build                 # 从仓库根目录，BobIme.slnx
dotnet test
src/BobIme.Shell/bin/Debug/net10.0-windows10.0.19041.0/BobIme.Shell.exe --check   # 码表/结构体尺寸/钩子/注入通路
src/BobIme.Shell/bin/Debug/net10.0-windows10.0.19041.0/BobIme.Shell.exe           # 常驻，托盘退出
```

码表路径按 `BOBIME_DICT` / `BOBIME_PINYIN` 环境变量、`--dict=` / `--pinyin=` 参数、
输出目录 `dict\` 里的默认文件这个顺序找。找不到拼音表就退回纯五笔。

`dotnet run --project tools/BobIme.Probe -- -q khlg -q zhongguo` 批量看候选，
不带 `-q` 进交互式敲码。

常驻的 `BobIme.Shell.exe` 会锁住 Debug 输出目录，重建之前先把它结束，重建后按原路径重启。

## 图标与安装包

- 图标源图在 `vibe_images\`，`assets\app.ico` 由工具生成：
  `dotnet run --project tools/BobIme.Icons -- build <源图.png> assets/app.ico 40`。
  那个 40 是往里收的像素数，专门用来把源图右下角的「AI生成」水印裁在框外；
  徽章包围盒按整行整列覆盖率取，不靠肉眼量坐标。
- `app.ico` 同时是 exe 的 `ApplicationIcon`、托盘图标（按 `SM_CXSMICON` 挑档）、
  快捷方式图标和安装包的 `SetupIconFile`。
- `app-en.ico`（英文模式的「A」徽章）只当托盘图标，源图是拿 `app.ico` 那张做图生图、
  只把字换成 A 得到的；`analyze` 量出来没有水印，所以 inset 传 0。
  底色是琥珀/橙的渐变，跟中文那张蓝底分开——两张都是蓝底在 16px 托盘上根本分不出来。
- 出安装包：`bash installer/build.sh`，先自包含发布到 `artifacts\publish`，
  再用 Inno Setup 编 `installer/BobIme.iss`，产物在 `artifacts\installer\`。
  Inno 没自带简体中文语言包，`.iss` 里以英文 `Default.isl` 为底覆写了几条看得见的
  `[Messages]`，所以这个脚本**必须带 UTF-8 BOM**，否则中文按 GBK 解读就花了。
- **`.iss` 的 `[Code]` 段是 Pascal，不是脚本小节**：注释只认 `//`、`{ }`、`(* *)`，行首分号会直接
  报 `'BEGIN' expected`；也没有 `Exit(值)`，要 `Result := ...; Break/Exit;`。这两个坑都是 ISCC 编出来的。
- `[Code]` 里的 `PrepareToInstall` 是升级时的兜底闸门：官方文档写明它**在 Setup 检查文件占用之前**调用，
  所以在这里 `taskkill /im` 请常驻进程退出、轮询到它没了（`taskkill` 回 128 就是查无此进程），
  等不到再 `/f` 强杀——重启管理器那一页根本不会停下来问，旧版残留的机器也照样能装。
  验证这段不用真装：`taskkill /im BobIme.Shell.exe` 就是那条优雅路径，新包 0.1 秒内退干净、
  应用程序日志里不再多崩溃事件。
- 版本号写在两处、必须一起改：`src/BobIme.Shell/BobIme.Shell.csproj` 的 `<Version>` 和
  `installer/BobIme.iss` 的 `#define MyAppVersion`。发布产物的 `ProductVersion` 形如
  `1.1.1+<完整 git sha>`，SDK 从提交号拼出来，设置「关于」页显示的就是它，所以**先提交、再 publish**，
  否则包里带的源码号是上一次提交。
- `.github/workflows/release.yml` 就是这套流程的自动化：推 `v*` 标签 → 核对两处版本号与标签一致 →
  `dotnet test` → 装 Inno Setup → `installer/build.sh` → 跑一次 `--check` → 建/更新 Release 并传安装包。
- `.github/workflows/ci.yml` 只管推 main 和 PR 时跑一遍 `dotnet test`，不出包也不发版，
  README 顶上那枚构建徽章指的就是它；发版徽章走 `v*` 标签那条。两条别合一条，
  合了以后每次推 main 都会去核对版本号、装 Inno，白等三十秒还可能误建 Release。
- **winget 那条链路 2026-11-24 撤了，发版只走 GitHub Releases**：新包首次提交要微软维护者人工批准，
  1.1.3–1.1.8 六条 PR 全卡在同一个审核前面，上游 `manifests/b/bobvan9/BobIme` 至今不存在，
  `winget install bobvan9.BobIme` 其实装不到东西，代价却是每次 tag 多开一条 fork 分支、一条 PR、再往 main 回写四个清单文件。
  撤掉的是 `release.yml` 最后那步、`installer/winget-submit.sh`、`installer/winget/` 那套清单和
  `.github/workflows/winget-check.yml`，仓库 secret `WINGET_PAT` 一并删掉——现在这个仓库没有任何 Actions secret，
  推 tag 出包用不上它们；当年那个 PAT 本身还挂在账号的 tokens 页上，要作废得自己去撤。
  「检查更新」（设置「关于」页里的链接）读的是 Releases API，跟这条链路无关，没受影响。
  真要上架就从上游仓库手动提一次新包 PR，批下来以后再考虑把自动提交加回来。
- 现在是 `PrivilegesRequired=admin` 的全用户安装，默认目录 `C:\Program Files\BobIme`（要写系统目录，
  所以安装和升级都会弹一次 UAC）；开机自启写 HKLM 的 `Run` 项，对所有登录用户生效。
  安装时会顺手删掉早先按用户安装留下的 HKCU `Run` 项，免得登录后拉起两份进程挂两个钩子。

## 检查更新

打字过程一个网络调用都没有。常驻程序自己发起的固定联网只有查更新（见下），另两处是默认关闭的可选语音输入（见「语音输入」一节）和翻译（见「翻译」一节）。
查更新：启动 30 秒后自动查一次、之后每 12 小时一次（`UpdateNotice`），设置「关于」页里版本号后面的「检查更新」随时可手动查（`UpdateFlow`）。两处都只读 GitHub 上最新一版的标签，跟本机版本号比一下。

- 解析和比法在 `BobIme.Core.ReleaseInfo`：`FromJson` 只取 `tag_name` 和 `html_url`，缺字段、类型不对、整份不是 JSON 对象
  一律返回 null；`NormalizeTag` 去掉标签开头的 `v`（后面紧跟数字才算前缀，`version-2` 那种不动）；
  `IsVersion` 要求点分段、每段纯数字；`Compare` 逐段比数值，段数不足当 0，比法是「去掉前导零 → 先比长度 → 再按字典比」，
  不解析成整数所以几位数都不会溢出。任何一边不成形就退回整串字符串比，所以**调用方先用 `IsVersion` 挡掉认不出来的标签**，
  别让一个看不懂的标签变成「有新版本可以装」。放 Core 是因为这一段不该真连 GitHub 也能测。
- 网络那层在 `BobIme.Shell.UpdateChecker`：一个静态 `HttpClient`、超时 8 秒、请求头只带 `User-Agent` 和 `Accept`
  （GitHub API 没 UA 直接拒），返回 `UpToDate` / `Newer` / `Failed` 三态，异常一律折成 `Failed` 里那句 `Detail`，
  不把堆栈甩给用户。当前版本号取 `AssemblyInformationalVersion` 的 '+' 之前那段，跟设置「关于」页显示的是同一个来源。
- 自动提示在 `BobIme.Shell.UpdateNotice`：`ImeApplicationContext` 建好托盘后 new 出来，内部一个 WinForms `Timer`，
  先等 `FirstDelayMs`（30 秒）再查第一次，之后每 `IntervalMs`（12 小时）一次。查到 `Newer` 且比上次提示过的版本新
  （`ShouldNotify`），先记下标签再 `NotifyIcon.ShowBalloonTip` 弹气泡；点气泡（`BalloonTipClicked`）用
  `UpdateFlow.OpenInBrowser` 开下载页。提示过的标签存在 `%APPDATA%\BobIme\update-notified.txt`（纯文本一行，
  跟 `settings.json` 分开，不进导出/导入），同一版只弹一次；`Failed` / `UpToDate` 不吭声，自动检查里任何异常都吞掉，
  不能带崩常驻进程。系统把通知关了或开着勿扰时气泡不弹，只能靠设置「关于」页里的手动检查；设置「说明」页的联网范围里写明了这一点。
- **查到的地址只认 `https://github.com/` 前缀**：那个字符串最后要交给 `Process.Start(UseShellExecute = true)` 开浏览器，
  不能是响应里塞进来的别的协议或别的域名；前缀不对就当读不出来。
- 不下载、不校验、不自动装——查到新版只给出下载页（手动检查先问一句，自动提示点气泡才开），覆盖安装仍旧是人自己点的。这条是刻意的：
  自动装要提权，还会把「装上就不用管」变成「装上了它自己会动」。
- 入口是设置「关于」页里版本号后面那条链接，动作收在 `UpdateFlow`：构造「关于」页时把 `SettingsForm.OnAboutLink` 指给
  `InfoPages.Fill` 的 `onLink`，链接文字就是分发依据（`UpdateFlow.CheckLabel`）。同一个 `OnAboutLink` 现在还要认第二条链接「打开主页」：不是 `CheckLabel`
  就直接走 `UpdateFlow.OpenInBrowser` 开项目主页，那条不发消息、也不挂沙漏，本进程一个请求都不发（浏览器开页不算）。
  开浏览器这一步两边共用同一个方法，失败时只把地址原样留在框里给人复制。一个 `_running` 布尔挡重入，检查期间整张设置窗口 `UseWaitCursor` 挂沙漏；
  结果拿到手先收沙漏再弹 `MessageBox`——它阻塞，压着沙漏等人点确定没道理。`MessageBox` 都拿设置窗口当 owner，
  免得模态窗口把提示框压到后面。自家窗口在前台时不参与「按程序定档」的切档判定（`OnForegroundChanged` 里那句
  `WindowInfo.IsOwnProcess`），弹出来的对话框不搅用户正在打的字。
- 说明和关于原来是托盘里两个独立的 `TextDialog` 窗口（`TrayDialogs.cs`，已删），现在挪成设置的最后几页（现为「帮助」「说明」「关于」三页），排版和链接代码搬进了 `InfoPages`（`NewBox` / `Fill` / `FillHelp`）：
  .NET 的 `RichTextBox` 只有 `LinkClicked` 事件和 `DetectUrls`，托管的
  `Links` / `LinkColor` 没有、改字符属性的 `SetCharFormat` 是私有的（2026-11-22 反射核过成员表），所以下划线只能把那一小段
  挑出来用 `SelectedRtf` 重刷一遍——RTF 里显式给颜色，字号不写：半磅值是绝对的，写死会把 DPI 缩放带跑，控件默认字号跟正文同一档。
  链接区间自己记在 `List<(Start, Length, Text)>`，`MouseMove` 和 `MouseClick` 都拿 `GetCharIndexFromPosition` 判同一个区间，
  前者决定手型光标、后者决定给 `OnLink` 递哪个词。`InfoRow` 因此多了第三个参数 `Link`，「版本」挂「检查更新」、「主页」挂「打开主页」。

## 为什么不走系统输入法（TSF）

2026-11-20 走到 B1 就停了，`src\BobIme.Tip`、`tools\BobIme.TipRegistrar`、`docs\tsf-plan.md`
都删了（仓库外留了一份 `..\BobIme-tsf-backup.tar.gz`），结论记在这儿，别重复做一遍：

- .NET 的 `EnableComHosting` comhost 确实能在宿主进程里起 CoreCLR——从 CLR4 的 PowerShell 5.1
  就把对象建出来了，宿主进程名落进了构造日志。这条路本身没问题。
- TIP 名单 msctf 只从 **HKLM** 读：只写 HKCU 的 COM 注册对 COM 够用，但不提权时
  `Register`/`AddLanguageProfile`/`RegisterCategory` 一律 `E_FAIL 0x80004005`，提权后四个调用全 `S_OK`。
  接口 IID 和虚表顺序得从 `msctf.h` 抄（MS Learn 不发布这些），CLSID 可以从注册表现成条目反查。
- 登记完语言栏下拉里确实出现「Bob 五笔」，描述和注册表形状都跟微软自己的 TIP 一致，
  `EnumLanguageProfiles(0x0804)` 也列得出它——**但点它切不过去**，构造日志一条没写，
  说明 msctf 压根没实例化我们的 TIP。卡点在 Win11 的切换路径，不在 comhost、也不在 COM 注册。
  没试完的那步：改用 Vista+ 的 `ITfInputProcessorProfileMgr::RegisterProfile`
  （`TF_PROFILETYPE_INPUTPROCESSOR = 1`，虚表槽 8）而不是 `AddLanguageProfile`。
- 全屏游戏不是走 TSF 的理由：独占全屏那块 surface 任何外部窗口都画不上去，微软拼音能行是因为
  那些游戏自己集成了输入法。真要照顾游戏，方向是无边框窗口模式，再不行加剪贴板粘贴上屏兜底。

## 已知问题

- **记事本里打过一个标点，之后上屏的中文显示成空心方框。** 字是好的：关掉记事本再打开，
  同一批字就变回中文，没有错字。所以是记事本自己的渲染问题——它那个编辑控件在「物理键打标点、
  紧接着由注入上屏中文」之后没有重算字体回退。Word 和 Qoder 走各自的文本渲染，不受影响。
  别再往码表、代理对、`SendInput` 通路上找，那边查过都是对的。
- 提权窗口里收不到键：低级钩子被 UIPI 挡住，管理员权限运行的程序得另想办法。
- **远程控制时打不出中文（已修，1.1.17）**：2026-12-18 晚 1.1.15 / 1.1.16 两次「装完打不出中文」，
  一开始误判成低级钩子被系统静默摘掉；后来拿探针实测才看清：RustDesk 转发的键盘事件全带
  `LLKHF_INJECTED`，而钩子当时见注入位就一律跳过。现在只跳过带 `SelfInjectedTag` 的自家注入事件，
  见「钩子与注入事件」。
- **控制端在 RustDesk 窗口里打不了字、候选框弹到屏幕左上角（已修，未发版）**：2026-12-20 早，用户坐在另一台
  也装着 1.1.30 的电脑上用 RustDesk 远程控制本机（05:55:25 起入站会话，PID 5732），反映「想输入字符就在屏幕
  左上角弹出输入框，无法在本页面输入」。被控端（本机）没坏：这段时间的日志里注入键照常进钩子、Qoder CN 焦点判定
  「放行（带 TextPattern）」、06:24:23 还在「单敲切档 → 中文」。坏的是控制端那台的 BobIme：RustDesk 查看窗
  （Flutter）被语义闸门放行成组码，字母在控制端就被吃了（机理和日志证据见「按程序定档」的「远程控制查看窗口自动
  整窗放行」）。修法即那条自动整窗放行；1.1.30 上临时绕过：在控制端 BobIme 的规则表里加一行 `rustdesk.exe`
  并勾「整窗放行」。
- 低级钩子被系统静默摘掉的风险仍在（回调超 `LowLevelHooksTimeout` 就摘，应用收不到通知，
  托盘还亮着中文却只能打英文）：跨进程 UIA 光标查询已挪出 UI 线程并加 80 ms 超时（见「候选窗定位」），
  UI 线程上新加的同步跨进程调用同样得守住这个预算，否则还会复发。
- **默认输入语言得是「英语(美国)」**，装完先改（README「安装」第 2 步）。两条原因：编码字符按物理键位取
  （`(char)('a' + key.Vk - VirtualKey.A)`，`src/BobIme.Shell/ImeController.cs:172`），换成非 QWERTY 布局码就乱了；
  默认布局留给微软拼音那类系统输入法，它会和钩子两边同时组字。

## 验证的手法和边界

- 低级钩子只跳过带 `SelfInjectedTag` 的自家注入事件，别家 `SendInput`（不带标记）照常走进输入法——
  端到端可以用 SendInput 自己驱动钩子（会把键真的送进当前前台窗口，别在用户打字时跑）；纯逻辑照样收进单测。
  逻辑一律收进 `public` 的纯函数走单测；窗体要看长相就用一次性反射工程：`%TEMP%` 下建个 console 项目，
  `Assembly.LoadFrom` 载入 Debug 的 DLL，`form.DrawToBitmap` 存图。别用截屏，窗口被别的东西压着就拍到别人了，
  `DrawToBitmap` 也不用抢前台。从没 `Show()` 过的窗体 `DrawToBitmap` 只画得出边框，客户区一片空白——
  先把窗口挪到屏幕外 `Show()`、跑几轮 `Application.DoEvents()` 再画。日志写 `%TEMP%` 下的 UTF-8 文件，
  控制台在 GBK 代码页下会把中文吐成乱码，看着像读不到。
- `--check` 会打印码表条数、三档候选窗位置坐标、钩子安装和 SendInput 回读，是 Release 产物最便宜的验证。
