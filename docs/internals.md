# Bob 五笔 实现笔记

[README](../README.md) 讲怎么用，这份讲怎么实现：每个功能的判定落在哪个类型、为什么这么定、踩过什么坑。
改功能时记得同步设置「说明」页里的文案（`InfoPages.Usage`），那边写给用户看，容易和代码脱节。

## 目录

- `src/BobIme.Core` 码表加载、前缀查询、组码状态机、词序规则（`WordOrder`）。不碰窗口也不碰键盘，可以单测。
- `src/BobIme.Shell` 钩子、候选窗、符号面板、设置界面、配置读写（`AppSettings`）、光标定位、前台窗口事件（`FocusWatcher`）、退出请求（`QuitWatcher`，见「退出这条路上谁在问」）、SendInput 注入、自动更新（`ReleaseInfo` / `UpdateChecker` 查并解析 GitHub Release 与安装包摘要，`AutoUpdater` 下载校验并静默启动安装程序，`UpdateTask` 登记和触发每天凌晨 3 点的计划任务，`StartupUpdate` 启动时就触发一次并带 `--auto-update` 兜底，`UpdateFlow` 是设置「关于」页里那条链接的动作）、语音输入（`Speech/`：触发键状态机、麦克风采集、豆包实时/一句话识别、远程窗口剪贴板粘贴 `ClipboardPaster`、浮层，见「语音输入」）、设置「说明」「关于」两页的文本与排版（`InfoPages`）、托盘常驻（右键菜单：符号输入、启用输入法、启用语音输入、标点档二选一、输入档四选一、设置…、退出）。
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
  `SendInput` 的返回值是系统真正收下的事件数，少于要送的条数就写一行 `上屏被拦` 进 `input.log`
  （被 UIPI 或注入防护挡住时只收走一部分，以前不看返回值，用户看到的就是「字没了也没有解释」）。
  钩子回调里 `raw.dwExtraInfo == SelfInjectedTag` 的事件原样放行、不过 `OnKeyDown` / `OnKeyUp`，
  否则自己送出的字会被钩子当按键再吃一遍。
- **不能见 `LLKHF_INJECTED` 就跳**：RustDesk 这类远程控制软件转发的键盘、辅助工具注入的按键全带注入位。
  2026-12-18 晚 1.1.15 / 1.1.16「装完打不出中文」查了半天，真相就是钩子按注入位把这些键全跳了——
  人坐在机器前用硬件键盘正常，远程时就哑（`--cm` 进程在会话 1 里转发键盘）。现在只认 `dwExtraInfo` 标记，
  别家注入的照常走输入法；`HookInjectionTests` 和 `TextInserter.Key` 的标记有单测守着。
- 挂钩子的进程自己用 SendInput 上屏前，记得别给 `dwExtraInfo` 填别的值——不带 `SelfInjectedTag` 的
  Unicode 事件会被自己的钩子当按键处理（`KEYEVENTF_UNICODE` 的 `vkCode` 是 0，走「其他按键」分支）。
- **放行窗口**：`LowLevelKeyboardHook.CaptureOwner` 是按键录入框那个窗口的句柄，`Capturing()` 在前台是它时为真——这个窗口在前台时按键全归窗口自己，不进输入法。
  放行不等于什么都不记：修饰键账本（`_downModifiers`）在 `Capturing()` 之前照记，已吞过的键抬起仍旧吞掉，
  `OnKeyUp` 回调也照发——不然 Ctrl/Alt 在放行窗口里松开后账本里一直留着「还按着」，回到普通窗口打字全被当成组合键；
  语音的 `_ignoreUntilUp` 同样靠这次 keyup 清掉。
- **抬起丢了不赖死**：钩子回调超过 `LowLevelHooksTimeout` 被系统跳过、锁屏/UAC 换桌面等情况下 keyup 收不到，
  `_swallowed` 会留着「还按着」的记号，下一次同键按下被吞掉却没反应。
  这里用一套时间兜底（`LowLevelKeyboardHook.RepeatGapMs = 1500`）：系统自动连发两次 keydown 最多隔约 1 秒
  （首次延迟上限 1 s、间隔上限 0.4 s），`_swallowedAt` 记每次吞键/连发的时间，隔了 1.5 秒以上才来的同键按下当成新按下
  （`Unswallow` 后重新走 `OnKeyDown`，连发间隔内的照旧吞掉并刷新时间）。单测：`HookInjectionTests.Swallowed_key_recovers_when_its_keyup_was_missed`。
- **纯 Alt 组合键先扣物理 Alt**：快捷键设成 `Alt+D` 时，旧钩子先把物理 Alt 按下放给了目标程序，后面只吞 D，
  记事本等目标只收到一个孤零零的 Alt，于是弹出菜单字母提示（目标进入菜单模式）。现在只要当前有生效的
  「Alt 不带 Ctrl」组合键（`KeyBinding.IsPlainAltCombo`，可再带 Shift），`Program.ShouldDeferAlt` 就返回 true：
  语音（启用的触发键）、`ImeController` 当前有效的切换键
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
    `Alt+点击`/`Alt+滚轮` 照常生效；按键按下还会通过 `OnMouseDown` 报屏幕坐标，符号面板据此在点面板外（含桌面空白）时收起。
  - 放行窗口分支只做状态清理不补发裸 Alt（`HandleAltKeyUp(deliverBare: false)`），避免 Alt 泄漏进录入窗口。
  - `DeferAlt.Pending` 期间修饰键（Ctrl/Shift/Win）照常放行；补发的 Alt 全部带 `SelfInjectedTag`，钩子会直接放行。
    单测见 `HookInjectionTests`（扣住/放行/裸 Alt/连发/`Ctrl+Alt`/Shift/鼠标）与 `ImeControllerTests`/`SettingsTests`；
    临时探针用真实钩子和 `SendInput` 核过 `match`（目标零消息、`GUITHREADINFO flags=0`）、`unmatched` 补 Alt 后收到完整组合、
    `bare` 复现菜单模式、原生菜单 `Alt+E` 打开、`Alt+F4` 关闭表单、`Alt+Tab` 切窗、`Alt+Shift` 的 Alt 先于 Shift 到达、
    绑定的 `Alt+Shift+D` 目标只收到裸 Shift、`Alt+点击` 时鼠标消息里 `altDown=True`。

## 按程序定档

设置里分两张互不相干的名单：「按程序定档」的规则表 `WindowRules`，一行一个程序，两列：程序名、默认档位（英文档 / 中文档）；
以及「整窗放行」的程序名单 `PassThroughWindows`，只存程序名，界面单独占一页。
中文档只把中文模式打开，码表档仍旧用当前那一档——`ActiveSource` 在英文档期间没被动过，
所以顶回中文就是回到用户自己那套五笔/拼音/混合。两张名单里都没有的窗口不插手。

- 换前台窗口用 `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` 听，不轮询：切窗口不多，但每次都得当场办完，
  晚了的话用户敲下的第一个字母已经进了候选窗。回调跑在自家消息循环上（`WINEVENT_OUTOFCONTEXT`），
  所以 `_held` 不用加锁。`FocusWatcher` 只管把新前台句柄递出来，进程名和换档都在 `ImeApplicationContext`。
- 进程名取 `GetWindowThreadProcessId` → `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` →
  `QueryFullProcessImageNameW`（`WindowInfo.ExeName`）。以管理员权限运行的程序读不到路径，
  那种窗口本来也收不到钩子的按键（UIPI），规则表对它们同样无从生效。
- 比对和整理都在 `WindowRule`（放行名单在 `WindowPassThrough`，共用 `WindowRule.Key`）：程序名只认文件名、
  忽略扩展名与大小写、两边都去空白，所以填 `wow`、`Wow.exe`、贴进来的完整路径算同一个；
  两张名单各自的 `Normalize` 顺手去重并截到 `Max`（32）条，`Duplicates` 单独给设置界面用——保存时撞车要提示，
  不能悄悄丢掉后一条；`WindowPassThrough.Overlap` 还拦同一个程序同时出现在定档表和放行名单里。
  规则表存文件的短记号是 `程序名:档位`，放行名单是纯程序名数组（JSON 键 `passThroughWindows`）。
  旧版把整窗放行混在规则表里（`程序名:档位+pass` / `wow+pass`），`WindowRule.Parse` 仍认这些旧记号，
  `AppSettings.Normalized` 把带 `+pass` 的条目迁到 `PassThroughWindows` 并从 `WindowRules` 里去掉，所以读旧配置不用手工改。
- 放行名单里的程序走另一条路：不参与档位判断，只把前台闸门置成 `ForegroundGate.PassThrough`。
  `ApplyForeground` 先查放行名单（`WindowPassThrough.Matches`），再查定档规则表（`WindowRule.Find`），最后才是远程控制查看窗口的自动放行。
  闸门位于 `OnKeyDown` / `OnTapKey` 最前面，早于三条切换键的比对——放在后面等于仍把切换键吞掉再交还，
  程序照样收不到；单敲切档（`OnTap`）在整窗放行、看不见的前台、非文本焦点下同样不响。
  普通放行窗口一个键都不判；远程控制查看窗口（`_remotePassThrough`，自动放行或命中放行名单时按 `RemoteViewer.IsViewer` 认定）
  例外，`OnKeyDown` 的放行分支里仍问 `_voice.OnKeyDown(key)`，语音触发键可吞，识别文字改走剪贴板粘贴（见「语音输入」的「上屏」）。
  前台对按键的处置统一成一个四态枚举 `ForegroundGate`（`Compose` / `PassThrough` / `Hidden` / `NonText`），
  只跟随真正的前台窗口整值改写，不会留下旧布尔标志：自家窗口和 shell 窗口不参与换档，但要回到 `Compose`
  并把语义闸门松开，否则在游戏里打开设置界面就填不进程序名。它在钩子回调线程只读、在消息循环整值改写，
  跟 `_held` 一样不用加锁。进入不放行的三档统一走 `EnterBlocked`：换了状态就先 `_controller.Reset()`
  并 `HideComposition()`，丢掉未完成的编码，避免切出后由某个键顶上屏。
  档位不做替换：用户进入之前是什么档，出来还是什么档。
  这项针对自行占用 `Ctrl+Space`、单敲 Shift 的程序；与「英文档」的区别是英文档仍旧会吞掉这两个键。
  保存设置后用 `GetForegroundWindow()` 重算一次（`ApplySettings`），改表不必等下一次切窗口。
- **远程控制查看窗口自动整窗放行**（`RemoteViewer.IsViewer`，2026-12-20）：`ApplyForeground` 认完程序名就判，位置在
  **「看不见」判定之前**（2026-12-31 挪的，见下），`rule is null && RemoteViewer.IsViewer(exeName)` 就 `EnterBlocked(PassThrough, remotePassThrough: true)`、
  `_gateArmed = false`，日志「远程控制窗口自动放行，闸=整窗放行」。放行名单命中时若程序名也是 RemoteViewer，同样置 `_remotePassThrough = true`。名单（`WindowRule.Key` 折算过的程序名）：
  rustdesk、bkremote、todesk、anydesk、sunloginclient（向日葵）、teamviewer、vncviewer、tvnviewer、moonlight、parsecd。
  **为什么必须排在「看不见」判定前面**：BkRemote/RustDesk 的会话窗自报「最小化 / 不可见」——顶层那个 `RustdeskMultiWindow`
  停在 `-32000`（160×28）、`IsWindowVisible` 为假、`IsIconic` 为真，用户真正看着的是它里面的子窗；`GetForegroundWindow()`
  给回来的却是这个顶层窗。照普通窗口判就成了「看不见（最小化），闸=隐藏前台」，`_remotePassThrough` 一并清掉，
  门槛判据全落空：2026-12-31 在 BOBPC 上实测，18:20:02 同一个 `hwnd=0x10688` 判成「远程控制窗口自动放行」，
  18:21:14 又判成「看不见（最小化）」，18:22:14 那段语音识别完 106 字「上屏」却全丢——走的是 `SendInput` 分支。
  程序名认得出来就一律按查看窗处理，不管它自报看得见与否。
  `bkremote` 是 BkCad 内置的远程协助客户端：BkCad 用的是改名后的 RustDesk 1.5.5（`BkRemote.exe`），
  由 `BkCad.App/Remote/RemoteSessionHost` 拉起独立顶层会话窗（主窗类 `FLUTTER_RUNNER_WIN32_WINDOW`、标题带 `BkRemote`，会话窗类 `RustdeskMultiWindow`），
  并不嵌进 `BkCad.exe`；所以 BobIme 看到的前台进程是 `BkRemote.exe` 而不是 `rustdesk.exe`／`BkCad.exe`。
  它在 UIA 里和 RustDesk 一样只报 Flutter Pane，不自动放行就仍会在控制端组码吞键。
  为什么要有这条：坐在 A 机用 RustDesk 看/控 B 机时，A 机的前台是 RustDesk 的查看窗（`rustdesk.exe`，
  Flutter 的 `FLUTTER_RUNNER_WIN32_WINDOW`）；它在 UIA 里焦点元素只报 Pane（50033）、没有 TextPattern，
  `FocusGate` 把 Pane 归在放行里，A 机的 BobIme 于是进组码——敲的字母被 A 机截走组码，根本发不到 B 机，
  页面里当然没有字；候选窗在 Flutter 窗里既没系统光标也没 TextPattern，退到鼠标锚 `GetCursorPos()+(0,24)`，
  鼠标停在左上角就弹到屏幕左上角。证据在本机自己的日志里：12-19 本机当控制端时 `input-2026-12-19.old.log` / `.log`
  共 37 条提到 rustdesk.exe 的日志行，其中 33 条是 `类=FLUTTER_RUNNER_WIN32_WINDOW：语义闸门装，闸=组码`，
  22:00:31 与 22:02:03 紧跟 `焦点判定 放行（控件类型 50033，0 ms）→ 闸=组码`。往 B 机发的键照旧走注入钩子
  （1.1.17 起照收 `LLKHF_INJECTED`），B 机的 BobIme 正常组码、候选贴在 B 机光标旁（远程画面里看得见）。
  整窗放行后控制端连单敲切档也不响（闸≠组码被拦），只有被控端的输入法跟着切，两边不再一起跳档。
  在「按程序定档」表里给该程序单独写了规则时以定档规则为准（`rule is not null` 不走自动放行；想在远程控制窗口里打字就把它加进定档表，想显式放行就加进「整窗放行」名单）。
  语音输入例外：远程控制查看窗整窗放行时（`_remotePassThrough = true`）`OnKeyDown` 的 PassThrough 分支仍把按键喂给
  `_voice.OnKeyDown(key)`（要求 `_controller.Enabled`），触发键吞掉、其他键原样放行；`ShouldDeferAlt` / `ShouldDeferAltWithShift`
  也按远程语音的 Alt 触发键决定要不要扣 Alt。识别结果不直接 `SendInput` Unicode 字符（远程查看窗不会把注入的 Unicode 字符转给被控端），
  而是由 `Speech/ClipboardPaster.cs` 分步上屏：界面线程备份原剪贴板 → 写入 `UnicodeText` → 等 250 ms 让查看端同步剪贴板 →
  用带 `SelfInjectedTag` 的 `Ctrl+V` 虚拟键 `SendInput`（`TextInserter.SendPaste`，发前确认前台仍是原窗口且修饰键已松开）→
  等 400 ms 后恢复原剪贴板；连续定稿排队依次粘贴，前台变了或写剪贴板失败就放弃这次粘贴并记日志。
  「要不要走剪贴板」由 `Program.PrefersClipboardForVoice` 判：闸门快照为真**或**此刻前台窗口的程序名认得出是查看端。
  只信闸门快照不够——闸门是换前台那一刻采的样，查看窗自报不可见时快照已经变成「隐藏前台」，
  定稿那一刻再取一次前台程序名才拦得住（同一条 2026-12-31 的现场）。
  `mstsc.exe` / `msrdc.exe` 故意不在名单：RDP 客户端自己转发本地输入法的组码上屏，放行反而在没装中文输入法的机器上打不了中文。
  相关单测见 `SettingsTests` 的 `RemoteControlViewers_AreRecognised` / `OtherPrograms_AreNotRemoteViewers`。
- 目标档在 `ModeOnTarget`：查表拿到那一条的档位，英文档给 `InputMode.English`，中文档给「中文模式开着、
  码表档原样」，表里没有就返回 `null` 不插手。一个程序在定档表里只有一条；运行时先看放行名单再看定档表，
  同一个程序同时出现在两张名单里时放行优先，设置界面保存时会直接拦下不让并存。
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
  单列成 `ForegroundGate.Hidden`：不组码、不出候选窗，键原样放走（语音快捷键照样生效）。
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
  新增输入排查日志 `InputLog`：`%APPDATA%\BobIme\input-yyyy-MM-dd.log`（和语音日志一样按天、256 KB 轮转、留 7 天，启动时也记版本行）：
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
  没挂规则时这一步整个跳过，合流的配额照旧；只有一套码表（单档）时也整个跳过——
  码表自己查的时候已经按本表规则排过，合流之后还是同一条流，再排一遍是纯重复劳动。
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
符号：直径 `⌀`、深度 `↧`、角度和素数 `°′″`、形位公差 `⏤▱○◎⊙⊕`、沉孔锪孔 `⌴⌵`、`㎜㎛㎫` 这类单位。

- 面板不激活，所以点它不会把前台抢走，`SendInput` 的字仍旧落在他的光标上（见「不抢焦点的浮层」）。
- 点格子只上屏、不关面板，连着点几个就出几个；× 或点面板外的任意位置（包括桌面空白处）关闭，标题栏可以拖，但重新打开仍旧回到设置里那个位置。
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

## 卡住诊断快照（连续按中英切换键）

用户反馈「有时突然打不了中文、只能打英文，退出重开才好」，而且会反复按中英切换键想切回来
（默认是左 Shift 单敲，客户可以在设置里换成任意单敲修饰键或任意组合键）。
这里盯的是**设置里实际配的那个中英切换键**（`_settings.EnglishToggle`），不是写死的某个键；
反复按它凑满一轮就采一份现场快照写进 `input-yyyy-MM-dd.log`，不用等用户复现后再翻整天的日志。

- **单敲形态的钩子路径**（`ImeApplicationContext.OnTapKey`）：每收到一次单敲（抬起、且按住期间没碰别的键）就喂 `TapBurstDetector` 一下。
  `OnTapKey` 在整窗放行 / 隐藏前台 / 非文本焦点被拦之前就进来了，所以闸卡住、输入法停用、切了没反应这些情况都算数。
- **组合键形态的钩子路径**（`OnKeyDown` 开头的 `NoteToggleCombo`）：`EnglishToggle.IsCombo` 时按 `Matches` 对照客户配的修饰键和主键，
  同样排在所有闸门之前，闸拦着、停用照记；按住不放的自动连发靠 `RepeatGapMs`（1500 ms，和钩子吞键同一条规矩）加 `OnKeyUp` 清记号滤掉，不算新的一下。
- 两条钩子路径在 `NoteToggleBurst` 合流：凑满 `TapsToTrigger = 3` 下且相邻间隔都 ≤ `MaxGapMs = 1500` ms 算一轮，一轮报一次，
  之后冷却 `CooldownMs = 15 s`（防止一直按把日志刷满）；间隔超了就从这一下重新数。触发文字写明配的键：
  「中英切换键（左 Shift 单敲）连续 3 次（间隔 … ms）」或「中英切换键（Ctrl + 空格）连续 3 次（…）」。
  快照交给消息循环（`Post`）去采去写，不在钩子回调里开文件。
- **物理键轮询兜底**（`TapKeyPoller` + `PollTapKey`，`System.Windows.Forms.Timer` 每 `IntervalMs = 50` ms 一跳）：
  低级钩子被系统静默摘掉或不再回调时钩子那两条路径都不会响，轮询直接读 `GetAsyncKeyState` 看物理键态补上。
  单敲形态看切换键本身，钩子最近一次收到它（`LastTapKeyTick`）超过 `HookSilentMs = 500` ms 没更新、或最后收到的是按下不是抬起
  （`LastTapKeyWasUp`，抬起丢了），算「钩子没接住」；组合键形态用 `TapKeyPoller.ForCombo`，看主键按下时要求的修饰键
  （`InputDiagnostics.ModifiersMatchPhysical`，左右不分、多按不算）是否一起按着，钩子最近还收到过按键（`LastEventTick` 新鲜，
  `HookSilentMs` 内）说明 `OnKeyDown` 那一路已经记过、不重复计数，钩子哑了才由轮询兜底。
  按住超过 `MaxHoldMs = 800` ms 不算（长按 Shift 打大写之类）。单次按 `LogThrottleMs` 节流写一行
  「按键轮询：中英切换键（…）按下 N ms 后抬起，钩子没接住（…）」，连续 3 次（同一套 `TapBurstDetector` 规则）直接采快照。
  锁屏 / 登录 / UAC（`LockApp.exe`、`LogonUI.exe`、`consent.exe`）的安全桌面不送普通桌面钩子，看到这些前台就 `Reset()` 跳过。
  切换键没绑定（`IsNone`）时轮询不动。
- **快照内容**（`CollectStuckSnapshot`，每行一条、缩进）：
  版本 / 系统 / PID / 已运行分钟；控制器（启用、中文模式、挂的码表、是否组码中、编码**长度**、候选**数**、页码）；
  键位（四个绑定写 `KeyBinding.Token`、单敲切英文是否提交编码、语音开关与会话中、定档规则条数、放行名单条数）；
  闸门（`GateName`、语义闸门装没装、`_foregroundSerial`、焦点询问悬了多久）；
  上次焦点判定（`DescribeAnswer`、代数、多久以前——代数对不上当前 `_foregroundSerial` 说明已过时）；
  档位记账（`_held` / `_forced` / 顶着的窗口）；此刻前台（`WindowInfo.Describe`、看不见的判据、命中的定档规则 `Token`、是否命中放行名单、最近用户前台）；
  候选窗可见否；最近一次按键（`NoteKey` 记的处置路径 + 吞键 / 上屏 / 组码中三个标志，见下）；
  物理修饰键（`GetAsyncKeyState` 读左右 Shift/Ctrl/Alt/Win）和 CapsLock；`_hook.DescribeState` 五行：
  钩子装没装、切档键、单敲已备好、重入、放行窗口；修饰键账本对照（`InputDiagnostics.DescribeModifierLedger`：
  `账本=…；物理按下=…`，账本里有但物理没按着标「抬起多半丢了」，物理按着但账本没有也单列——账本卡着 Shift
  就是「只能打英文」的另一条常见路子）；被吞键及已吞多少 ms；Alt 延迟状态；钩子活性（最近按键事件多久以前、累计条数、
  最近收到切档键多久以前及按下/抬起）。
- **最近事件附录**：`InputLog` 在内存留最近 `RecentCapacity = 50` 条（`RecentEvents` 环形缓冲）。快照的头部行进环形缓冲
  （下一份快照能看到上一份），明细和附录不再回塞，否则快照自己会把旧事件挤掉；`InputLog.WriteSnapshot` 把头部 +
  明细 + 最近事件（按各自原时间戳）整理好后一次交给 `FileLog.AppendDatedLines` 追加，分天 / 256 KB 轮转 / 留 7 天口径同 `AppendDated`。
- **不记内容**：快照里只有状态、数量、键位记号（`tap:lshift` 这类）和窗口描述，不记编码内容、上屏文字、API Key。
  最近按键（`NoteKey`）只记走了哪条路径（整窗放行 / 语音触发键 / 隐藏前台 / 非文本焦点 / 非文本询问超时放行→控制器… /
  控制器上屏 / 控制器吞键 / 控制器放行）和标志，不记是哪个字符键。
- 单测 `InputDiagnosticsTests` 29 条：爆发检测（3 连击带间隔、慢间隔重数且丢掉旧间隔、冷却、`Reset`）、`RecentEvents`（容量与顺序、
  非法容量）、`TapKeyPoller`（钩子正常时安静、钩子从没见过键、只见按下没见抬起、最后一次太久远、长按忽略、第 3 次带爆发、
  换键重置、`Reset`）、组合键形态（`ModifiersMatchPhysical` 精确匹配、`ForCombo` 钩子还在收键时跳过、钩子哑了算没接住、
  从未收到过事件、第 3 次带爆发）、键名显示与 `YesNo`、账本对照三种（账本残留、物理漏记、通用 `VK_SHIFT` 对左右都算）、
  钩子活性记号和 `DescribeState`、`FileLog.AppendDatedLines`（逐行时间戳、轮转、空列表不写文件）。

## 设置

托盘菜单「设置…」开 `SettingsForm`，配置模型和读写都在 `AppSettings`，文件是 `%APPDATA%\BobIme\settings.json`。

- 界面拿到的是 `Clone()` 出来的副本：「保存」才回写并落盘，「取消」或直接关窗口就丢掉；
  「恢复默认」只是把控件填成 `new AppSettings()`，还得再点一次保存。
  `Clone` 走 `MemberwiseClone` 再另起四个列表，不逐项手抄：手抄那份每加一个设置项都要记得补一行，
  漏掉的表现是「设置页改了不生效」而且没有任何测试会红。现在由 `Clone_CopiesEverySettablePropertyAndNobodyElseSharesAList`
  用反射把每个可写属性都比一遍，新增属性忘了带过就会红。
- 落盘是**先写 `settings.json.tmp` 再 `File.Move` 覆盖**，不是直接往正式文件里写：写到一半断电或磁盘满就只剩半截 JSON，
  `Load` 读到坏文件静默退回默认值，用户看到的是「所有设置突然全丢了」而原文件已经被覆盖。换不上去时正式文件仍是上一份完整配置。
- 界面分八页（`TabControl`：常规 / 候选 / 词序 / 按程序定档 / 整窗放行 / 语音 / 说明 / 关于）。`BeginPage(标题)` 开一页、挂一个
  `TabPage` 并换上一张新的两列表 `_outer`；`BeginBlock(折行宽度, 标题)` 开一块（块内仍旧是左标签、右控件两列），
  `Flush()` 把攒下的块并排摆成一行，只攒了一块就跨两列。各页并排的是常规页的「启动档位 | 快捷键」「符号面板 | 配置文件」、
  语音页的「语音输入 | 豆包语音识别」；候选、词序、按程序定档、整窗放行四页的块各占一整行。
  「保存 / 取消 / 恢复默认」排在页签外面下方的 `root` 里，不跟着页面滚。说明文字按所在那一档折行宽度封顶
  （`BlockNoteWrap` 560 / `WideNoteWrap` 1160），窗口宽度由宽的那几块管着，不会跟着最长的一句往宽里撑。
  构造末尾对每页各量一次 `PreferredSize`，宽高取最大那页再加 `PageSlack`（12 像素：实际排版比量出来的会多几像素，
  贴着边会冒出一条没用的滚动条）；`TabControl` 边框和页签条吃掉多少宽高靠一次临时尺寸量差值，所有页同一个尺寸，
  切页时窗口不跳。装不进工作区就夹住页签区高度、让 `TabPage.AutoScroll` 自己滚。
  最后两页「说明」「关于」不走 `BeginPage`：`InfoTab(标题, 控件)` 把 `InfoPages.NewBox(_bodyFont)`（铺满页签的只读 `RichTextBox`）
  挂进 `TabPage`，`InfoPages.Fill(...)` 排版；它们不进 `_pageGrids`，窗口大小仍由前六个设置页定。
  「关于」页的链接回调是 `OnAboutLink`。说明和关于原来是托盘菜单里的「说明」「关于」两个独立窗口（`TextDialog`），现在托盘只剩「设置…」「退出」。
- 导出走 `Save(path)`，写的是 `ReadDraft()`，也就是界面上这一份，没点保存的改动一起带走；
  导入走 `TryLoadFrom(path)`，值先 `WriteControls` 铺到控件上，仍要点「保存」才落盘。
  读文件有两条路，别混：`Load` 是给常驻进程兜底的，坏文件静默回默认值；
  `TryLoadFrom` 给导入用，读不到、JSON 坏了、或者压根不是这份配置都返回 false，界面才说得出「这个文件不对」。
  认身份靠文本里出现几个只有我们才写的属性名之一（`startupMode`、`windowRules`、`passThroughWindows`……），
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
- 两个功能绑到同一个键时 `FindToggleConflict()` 拦下保存：中英切换、标点切换、停用热键和启用中的语音触发键撞车，一个键就同时做两件事。
  语音没启用时它名下的键不参与查重。
- 「语音」页的「语音输入」「豆包语音识别」两块：开关、触发键、触发方式（按住 / 按一下）、出字方式（整句 / 边说边出）、语义顺滑、「麦克风」行的测试麦克风、API Key、资源 ID。
  「启用语音输入」受 `VoiceAvailability.BlockReason(hasMicrophone, apiKey)` 管：本机没有麦克风（`MicrophoneCapture.HasDevice` = `waveInGetNumDevs() > 0`，结果缓存 3 秒——
  每按一个键刷状态都要问一遍，插拔麦克风差这几秒看不出来）或 API Key 空着，
  `RefreshVoiceGate` 就把勾去掉、勾选框置灰，下面 `_voiceGateHint` 红字写明缺什么（两种都缺时两句并一句）；`_voiceApiKey.TextChanged` 边填边判，填上马上能勾。
  构造末尾先把 `_voiceApiKey.Text` 填上再 `WriteControls`（`WriteControls` 末尾也调 `RefreshVoiceGate`），
  免得先铺勾选状态时 Key 还没进框、被误判成没填。保存时不再单查语音 Key（勾不上就带不出 true）。
  凭据框不归 `WriteControls` 管：构造末尾单独填一次，「恢复默认」「导入配置」都不动它；
  点「保存」后由 `Program` 比较新旧值，变了才写凭据文件（`VoiceCredential` `voice-key.txt`，在 `%APPDATA%\BobIme\`），
  写失败弹框说明本次改动只在当前运行里有效。这个字段不在 `AppSettings` 里，所以导出配置和安装包都带不走它。
- 凭证文件的落盘和日志追加抽成了共用件 `CredentialFile` / `FileLog`，`VoiceCredential` / `VoiceLog` 只是各给各的文件名；输入闸门的 `InputLog`（`input-yyyy-MM-dd.log`）同样走 `FileLog.AppendDated`（卡住诊断快照批量写入走 `FileLog.AppendDatedLines`，每行带自己的时间戳、只开一次文件）。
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
- 「按程序定档」和「整窗放行」分成两页、各用一张独立表格和一份独立名单（`WindowRules` / `PassThroughWindows`），
  不再混成同一张表的三列：前者两列（程序名、默认档位下拉），后者只有一列程序名。两页都配说明文字，写明各自管什么、区别在哪。
  「添加一行」插入空白行，「填成一条规则」（放行页写作「填入放行名单」）取打开设置之前那个前台程序的文件名
  （读不到就置灰），删行走「删除一行」按钮（跟着 `CurrentRow` 走，点按钮时焦点已经离开表格也不要紧），
  选中一行按 Del 是同一件事。保存时分别拦两张表内部的重复项，以及同一个程序同时出现在两页的跨页撞车
  （整窗放行完全不处理按键，和自动定档不能并存）；拦截在 `ReadDraft()` 归一化之前做，免得重复项被悄悄丢掉。
  旧配置里带 `+pass` 的条目在 `Normalized` 迁到放行名单，`WriteControls` / `WriteRules` 兜底拆开，不会再显示在定档表里。
  换档、放行的运行时判定见「按程序定档」。两张表读回的都是 `Clone()` 里另起的列表，界面里删一条不会当场改掉正在生效的那份。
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
- 符号面板因此只用鼠标：分组标签换类、格子直接上屏、× 或点面板外任意位置关闭，标题栏可以拖着走。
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
`MicrophoneCapture.HasDevice` = `waveInGetNumDevs() > 0`，结果带 3 秒缓存（同一句属性每次按键刷状态都会问一遍）。
触发键、触发方式、出字方式、语义顺滑全由用户在设置里自己定（`AppSettings`）：
`VoiceTrigger`（`KeyBinding`，任意单键或组合键、单敲修饰键也行，默认单敲左 Ctrl）、
`VoiceTriggerMode`（`Hold` 按住说话 / `Toggle` 按一下开始，默认 Hold）、
`VoiceOutputMode`（`Whole` 说完整句出字 / `Live` 边说边出字，默认 Whole）、
`VoiceSmooth`（请求里的 `enable_ddc`）、`VoiceResourceId`（默认 `volc.seedasr.sauc.duration`）。

- **钩子**：`LowLevelKeyboardHook` 多了 `OnKeyUp`（先清 `_downModifiers`、再回调、再查 `_swallowed` 决定吞不吞），
  抬起要通知到「按住说话」，所以 keyup 在吞掉的分支之前回调。普通整窗放行仍不判语音；远程控制查看窗的放行分支（`_remotePassThrough`）
  里问 `_voice.OnKeyDown(key)`，其余窗口在给 `ImeController` 之前问，返回 true 这个 keydown 就到此为止；`OnKeyUp` 无条件转给 `_voice.OnKeyUp`。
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
  最多 80 次（约 2.4 s）后硬送；否则 `Program.CommitVoiceText` 按当前前台分流：普通窗口 `TextInserter.SendText(text)`（Unicode `SendInput` 事件带 `SelfInjectedTag`），
  远程控制查看窗（`_foregroundGate == PassThrough && _remotePassThrough`）走 `Speech/ClipboardPaster.cs`：
  备份原剪贴板 → 写入 `UnicodeText` → 250 ms 后注入带 `SelfInjectedTag` 的 `Ctrl+V`（`TextInserter.SendPaste`，发送前重新确认前台窗口未变、修饰键已松开）→
  400 ms 后恢复原剪贴板；用 WinForms `Timer` 异步分步，不阻塞界面线程，多段定稿排队依次粘贴，剪贴板读写出错只记 `voice-*.log` 并放弃这次粘贴。
  按住说话松开后送字不会跟还没抬起的 Ctrl 拼成快捷键。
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
- **日志** `Speech/VoiceLog.cs`：按天写到 `%APPDATA%\BobIme\voice-2026-12-19.log`（和 `settings.json` 同目录；旧的固定名 `voice.log` 不再写），一行一条带毫秒时间戳；单日超过 256 KB 时旧文件改名成同日期 `voice-2026-12-19.old.log`，新建当天文件时删掉早于最近 7 天（`KeepDays = 7`）的 `voice-yyyy-MM-dd.log` 与 `.old.log`；写失败静默，绝不记 API Key。每次启动拿到单实例锁后，当天的 `voice`/`input` 日志各记一行 `启动：Bob 五笔 {版本}（源码 {commit}）`（`UpdateChecker.CurrentBuild`，没有提交号时只有版本）。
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
  远程窗口剪贴板粘贴的 `Ctrl+V` 事件序列（VK、按下/抬起标志、`SelfInjectedTag`、扫描码）在 `HookInjectionTests.Own_clipboard_paste_events_are_tagged_ctrl_v_down_and_up`。
  麦克风、WebSocket 实连和浮层外观没有真机冒烟。
- **托盘的「启用语音输入」勾选项**：原叫「语音输入」，2026-12-19 晚改名；和设置里的「启用语音输入」是同一个 `_settings.VoiceEnabled`，`ImeApplicationContext.ToggleVoice`
  翻转后写 `settings.json`（`SaveSettings`，写失败弹框说明只在本次运行有效），再 `_voice.Configure(_settings, _voiceKey)` 接上新状态并 `SyncStatus()` 刷勾；
  没有麦克风或没填 API Key 时菜单项置灰不可点，原来的勾开弹 Yes/No「要现在打开设置去填吗？」已删（`RefreshVoiceGate` 挡在门口）。
  `SyncStatus` 和菜单 `Opening` 都走 `RefreshVoiceGate`：按 `VoiceAvailability.CanEnable` 决定亮不亮，挡着时若配置里还留着 `VoiceEnabled=true` 就收回、`Configure` 并写回配置。触发键仍然只在输入法启用（`_controller.Enabled`）时接管按键。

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
- 自动更新的计划任务（`BobImeAutoUpdate`，详见「检查更新」）由安装程序提权登记：
  `[Run]` 里先把 `BobIme.Shell.exe --register-update-task` 以 `runhidden waituntilterminated` 跑一遍，
  不论图形安装还是静默更新都会执行；卸载时 `[UninstallRun]` 在 `taskkill` 之后用
  `schtasks /Delete /TN BobImeAutoUpdate /F` 删掉它。更新进程带的 `/RELAUNCH=1` 会让
  `[Code]` 的 `RelaunchAfterAutoUpdate` 返回真，`[Run]` 再用 `explorer.exe` 以普通权限重新拉起主程序——
  自动更新从最高权限计划任务起来，直接启动新程序会继承管理员令牌，绕一趟 explorer 才能回到登录用户的普通权限。
  原来的 `postinstall skipifsilent` 启动项在静默安装时跳过，不会重复拉起。

## 检查更新

打字过程一个网络调用都没有。常驻程序相关的固定联网只有自动更新（见下），另一处是默认关闭的可选语音输入（见「语音输入」一节）。
自动更新只在这三处发生：①每次启动——托盘起来 10 秒后请安装时登记的计划任务立刻跑一次，任务不在就自己起一个隐藏的 `--auto-update` 子进程（`StartupUpdate`）；
②每天凌晨 3 点的计划任务（`UpdateTask`）；③设置「关于」页里版本号后面手动点「检查更新」（`UpdateFlow`），查到新版问一句就当场装。
没有托盘气泡提示，也没有每 12 小时轮询——2026-12-31 用户明确要求删掉那一套。

- 解析和比法在 `BobIme.Core.ReleaseInfo`：`FromJson` 取 `tag_name`、`html_url`，并从 `assets` 数组里挑出与标签版本号对应的安装包
  （名称必须正好是 `BobIme-Setup-{NormalizeTag(tag)}.exe`，还要带合规的 `digest`——`sha256:` 加 64 位十六进制，归一成小写十六进制——
  以及 `browser_download_url`，`size` 读不到就记 0）。缺字段、类型不对、整份不是 JSON 对象一律返回 null；
  安装包缺失或字段不合格不影响读出版本和页面地址，只是 `Installer` 为 null，自动更新会跳过。
  国内更新点 `https://app.bkerp.cn/bobime/latest.json` 用同一份 JSON 结构，附件同样要带 `digest` 才能自动更新。
  `NormalizeTag` 去掉标签开头的 `v`（后面紧跟数字才算前缀，`version-2` 那种不动）；
  `IsVersion` 要求点分段、每段纯数字；`Compare` 逐段比数值，段数不足当 0，比法是「去掉前导零 → 先比长度 → 再按字典比」，
  不解析成整数所以几位数都不会溢出。任何一边不成形就退回整串字符串比，所以**调用方先用 `IsVersion` 挡掉认不出来的标签**，
  别让一个看不懂的标签变成「有新版本可以装」。放 Core 是因为这一段不该真连 GitHub 也能测。
- 网络查询层在 `BobIme.Shell.UpdateChecker`：一个静态 `HttpClient`、超时 8 秒、请求头只带 `User-Agent` 和 `Accept`
  （GitHub API 没 UA 直接拒），返回 `UpToDate` / `Newer` / `Failed` 三态，异常一律折成 `Failed` 里那句 `Detail`，
  不把堆栈甩给用户。当前版本号取 `AssemblyInformationalVersion` 的 '+' 之前那段，跟设置「关于」页显示的是同一个来源。
  `CheckAsync` 先查国内更新点 `https://app.bkerp.cn/bobime/latest.json`，网络失败、非 2xx、JSON 读不出、标签/页面地址/附件校验不过都算这一次不可用，
  自动回退到 GitHub Releases API（`https://api.github.com/repos/bobvan9/BobIme/releases/latest`）；两边都失败才把两边的原因拼进 `Detail`。
  **读到新版却没有可校验的安装包也算不可用**：国内更新点只给版本号、`digest` 对不上时，`CheckAsync` 会再去问一次 GitHub，
  由 `ChooseResult` 挑「能自动装的那条」——两边都给不出安装包才退回「只有版本号」的那条（让用户至少知道有新版），
  一条都读不到才是 `Failed`。1.1.33 那种「每天提示有新版、从不动手」的卡死就是这一档没兜住。
  `Result.Installer` 再验一遍：文件名与标签匹配、`NormalizeSha256` 是 64 位十六进制、下载地址是
  `https://github.com/bobvan9/BobIme/releases/download/` 或国内更新点 `https://app.bkerp.cn/bobime/`（后者还要求路径正好是该版本的 `BobIme-Setup-{版本}.exe`），
  且解析后的路径没有 `..`、空段；页面地址（给浏览器用）只认本仓库 GitHub Releases 页或 `https://app.bkerp.cn/bobime/`。不合格的安装包不报错，只是 `Installer` 为 null。
  `DownloadSources` 把当前 feed 给的安装包地址放第一位，再补上同一版本在 GitHub Releases 和国内更新点的地址（去重、只留可信地址），供 `AutoUpdater` 顺序回退；
  `SourceLabel` 只用于日志里标注来源，不写完整 URL。
- 手动「检查更新」在 `UpdateFlow`：查到 `Newer` 且 `Result.Installer` 有值时，先问「要现在下载并安装吗」——
  同意就**当场装**：复用 `AutoUpdater.InstallNowAsync`（同一套下载、SHA-256 校验、静默安装参数、旧包清理），
  载过程中挂一个无按钮的进度小窗（`DownloadProgressForm`，`IProgress<long>` 报已下载字节，`asset.Size` 已知就走
  0–100% 的连续条，大小未知就走跑马灯），装成后 `Application.Exit()` 主动退——安装程序要替换正在用的 exe/dll，
  它的 `PrepareToInstall` 本来也会来收；不同意则再问一句「要打开下载页吗」。
  `CanInstallNow` 就是这条判据（`Newer` 且安装包非 null），没安装包时退回原来的「只开下载页」提示。
  失败时提示去开下载页，原因写在 `update-*.log` 里。开浏览器用 `Process.Start(UseShellExecute = true)`；
  `_running` 布尔挡重入，检查期间挂沙漏、结果回来先收沙漏再弹框。
  1.1.37 之前这里只开下载页，用户点「检查更新」以为会升级、实际只跳浏览器，这是补上的那一档。
  「关于」页构造时把 `SettingsForm.OnAboutLink` 指给 `InfoPages.Fill` 的 `onLink`，按链接文字分发——`UpdateFlow.CheckLabel`
  走手动检查，「打开主页」直接走 `UpdateFlow.OpenInBrowser`，「打开日志目录」由 `SettingsForm.OpenLogsDirectory` 用资源管理器打开
  `%APPDATA%\BobIme`（不存在先创建，打不开弹框留路径），都不发消息也不挂沙漏。`MessageBox` 都拿设置窗口当 owner，
  免得模态窗口把提示框压到后面；自家窗口在前台时不参与「按程序定档」的切档判定（`OnForegroundChanged` 里那句
  `WindowInfo.IsOwnProcess`），弹出来的对话框不搅用户正在打的字。
- 自动更新执行体在 `AutoUpdater`（`BobIme.Shell.exe --auto-update`）：用 `Local\BobIme.AutoUpdate` 互斥量保证同一时刻只跑一个，
  日志写到 `%APPDATA%\BobIme\update-yyyy-MM-dd.log`（`UpdateLog` 走 `FileLog.AppendDated`，单日 128 KB、留 14 天，不记任何密钥）。
  查 `UpdateChecker`：`Failed` / `UpToDate` 记一行日志退出；`Newer` 必须有 `Result.Installer`，安装包大小超过 200 MB 直接跳过。
  下载到 `%LOCALAPPDATA%\BobIme\update\BobIme-Setup-{版本}.exe`（先写 `.download` 临时文件，10 分钟超时，边读边卡 200 MB 上限），
  按 `DownloadSources` 顺序逐个来源试，单个来源网络/HTTP/大小/摘要失败就记一行日志（只记“国内更新点”或“GitHub”）并换下一个，全部失败才退出；
  算 SHA-256 与更新源公布的摘要比对，不符就删掉临时文件报错退出；本地已有同名且摘要一致的安装包就复用。
  校验通过后先看除自己外是否还有 `BobIme.Shell` 进程在跑，拼参数
  `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-`（有常驻进程时再加 `/RELAUNCH=1`），用 `UseShellExecute = true` 启动安装程序，
  写一行日志后立刻退出——更新进程自己也是 `BobIme.Shell.exe`，安装程序的 `PrepareToInstall` 会 `taskkill /im` 连它一起收掉，
  早退出才不会自己锁住待替换的 exe/dll。启动安装程序后顺手删掉目录里以前的旧安装包。
- 计划任务在 `UpdateTask`：任务名 `BobImeAutoUpdate`，XML 用 `Task version="1.2"`，主体是当前用户的 SID
  （`WindowsIdentity.GetCurrent().User`）、`LogonType=InteractiveToken`、`RunLevel=HighestAvailable`，所以每天 3 点运行时由任务计划程序
  直接以管理员令牌启动，不弹 UAC。触发器有两条：`CalendarTrigger` 每天本地时间 03:00（`StartBoundary` 取登记当天 03:00，`DaysInterval=1`），
  以及延迟 30 秒的 `LogonTrigger` 兜底登录启动；设置里 `MultipleInstancesPolicy=IgnoreNew`、允许电池供电运行、`StartWhenAvailable=true`、
  执行时限 30 分钟。动作是 `BobIme.Shell.exe --auto-update`。XML 写成 UTF-16LE 临时文件，用隐藏的
  `schtasks.exe /Create /TN BobImeAutoUpdate /XML <临时文件> /F` 登记（登记需要管理员权限，只在安装程序里跑），随后删掉临时文件；
  `TryRun` 用 `schtasks.exe /Run /TN BobImeAutoUpdate` 请它立刻执行一次，结果都记进 `update-*.log`。
- 启动入口 `StartupUpdate`（1.1.39 起；原名 `UpdateNotice`，2026-12-31 按用户要求把气泡提示整个删了）
  仍由 `ImeApplicationContext` 建好托盘后 new 出来，WinForms `Timer` 先等 `DelayMs`（10 秒）。
  到点后在后台线程调 `UpdateTask.TryRun()`：成功即由计划任务以最高权限跑 `--auto-update`（静默下载安装），本进程不再管；
  失败（任务未登记、被删、无权限）就直接以隐藏子进程起一次 `--auto-update`——代价是安装那步弹一次 UAC，
  总比一直停在旧版本强。**没有托盘气泡、没有 12 小时轮询、没有 `update-notified.txt` 了**：
  老的「查不到任务就每 12 小时查一次 + 弹气泡 + 点气泡开下载页」那一整套按用户要求删除，
  触发更新的地方只剩三个——每次启动（含手动从托盘退出再启动、电脑重启后自启）、每天凌晨 3 点的计划任务、设置「关于」页里的手动检查。
  自动路径里的异常一律只记日志，不能带崩常驻进程。
- 国内更新点在 `https://app.bkerp.cn/bobime/`，页面源码放在仓库 `site/index.html`，用相对路径拉 `latest.json` 显示版本、安装包、大小和更新说明（Markdown 子集只在 DOM 里拼，不注入 HTML），
  与 BkCad 的 `/bkcad/` 下载页同一套视觉。镜像 `latest.json` 与 GitHub Releases 响应同形，`html_url` 指向镜像下载页，附件带 `size`、`digest: "sha256:<64 位十六进制>"` 和 `browser_download_url`；
  `site/publish.py` 在服务器上按版本号核对安装包名、算 SHA-256、清理旧安装包并原子替换 `latest.json`。
  客户端国内更新点下载和 GitHub 回退共用同一份 SHA-256，任一来源校验一致才会安装。
- 自动更新是后来按用户要求加的，早先「只提示、不下载、不自动装」的刻意策略到此为止。安全边界没有放宽：
  **只认本仓库 Release 或国内更新点里与标签同名、带公布 SHA-256 的安装包**，不完整或校验不过就绝不启动安装程序；
  任务只由安装程序提权登记、卸载时删掉，不开放任何远程触发。
- 说明和关于原来是托盘里两个独立的 `TextDialog` 窗口（`TrayDialogs.cs`，已删），现在挪成设置的最后几页（现为「说明」「关于」两页），排版和链接代码搬进了 `InfoPages`（`NewBox` / `Fill`）：
  .NET 的 `RichTextBox` 只有 `LinkClicked` 事件和 `DetectUrls`，托管的
  `Links` / `LinkColor` 没有、改字符属性的 `SetCharFormat` 是私有的（2026-11-22 反射核过成员表），所以下划线只能把那一小段
  挑出来用 `SelectedRtf` 重刷一遍——RTF 里显式给颜色，字号不写：半磅值是绝对的，写死会把 DPI 缩放带跑，控件默认字号跟正文同一档。
  链接区间自己记在 `List<(Start, Length, Text)>`，`MouseMove` 和 `MouseClick` 都拿 `GetCharIndexFromPosition` 判同一个区间，
  前者决定手型光标、后者决定给 `OnLink` 递哪个词。`InfoRow` 因此多了第三个参数 `Link`，「版本」挂「检查更新」、「日志目录」挂「打开日志目录」、「主页」挂「打开主页」。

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
  整窗放行」）。修法即那条自动整窗放行；1.1.30 上临时绕过：在控制端 BobIme 的「整窗放行」页登记 `rustdesk.exe`
  （当时旧界面是在规则表里加一行 `rustdesk.exe` 并勾「整窗放行」）。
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
