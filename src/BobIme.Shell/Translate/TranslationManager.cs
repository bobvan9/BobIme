using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using BobIme.Shell.Interop;

namespace BobIme.Shell.Translate;

/// <summary>
/// 翻译的总调度：快捷键判定在钩子线程，截图框选、调豆包、弹窗都在界面线程。
/// 两个入口：截图翻译（<see cref="BeginScreenshot"/>）和翻译窗口（<see cref="ShowWindow"/>），
/// 设置页的开关和快捷键通过 <see cref="Configure"/> 接上；托盘菜单也能直接调这两个入口。
/// 截图框选层、译文覆盖层和提示条挂到钩子的临时放行名单上：它们在前台时按键全交给窗口自己（只读，不用输入法）；
/// 翻译窗口不放行，里面还要用输入法打字。
/// </summary>
internal sealed class TranslationManager : IDisposable
{
    public const string MissingKeyNotice = "还没填豆包翻译（火山方舟）的 API Key：托盘右键 → 设置… →「翻译」页填写";

    private readonly Action<Action> _post;
    private readonly LowLevelKeyboardHook _hook;
    private readonly Action<string> _prepare;

    private bool _enabled;
    private KeyBinding _screenshotKey = KeyBinding.None;
    private KeyBinding _windowKey = KeyBinding.None;
    private string _target = TranslateProtocol.AutoTarget;
    private int _overlayFontPt = TranslateLayout.DefaultOverlayFontPt;
    private TranslateEngine _engine = TranslateEngine.Doubao;
    private TranslateTextProvider _textProvider = TranslateTextProvider.Microsoft;
    private string _apiKey = "";
    private MicrosoftTranslateCredential _microsoft = MicrosoftTranslateCredential.Empty;
    private XfyunTranslateCredential _xfyun = XfyunTranslateCredential.Empty;

    // 钩子线程只碰这几个：按住快捷键的连发不重复触发。
    // 抬起丢了（回调超时/锁屏/UAC 等）时，隔了远超连发间隔的同键按下要当成新按下重新触发，
    // 否则 _heldVk 一直挂在旧键上，这个快捷键就只剩「吞掉但没反应」。
    private uint _heldVk;
    private long _heldDownAt;

    /// <summary>测试用：可替换的毫秒时钟。</summary>
    internal Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    private ScreenshotOverlayForm? _overlay;
    private nint _overlayHandle;
    private Bitmap? _overlayShot;
    private TranslateOverlayForm? _resultOverlay;
    private nint _resultOverlayHandle;
    private TranslateNoticeForm? _notice;
    private nint _noticeHandle;
    private CancellationTokenSource? _pendingShot;
    private TranslateForm? _window;
    private bool _disposed;

    /// <param name="post">把活儿派回界面线程。</param>
    /// <param name="hook">给截图框选层、译文覆盖层和提示条挂临时放行。</param>
    /// <param name="prepare">弹窗前在界面线程上收个尾（收起候选窗、清掉组合、取消语音），参数是原因。</param>
    public TranslationManager(Action<Action> post, LowLevelKeyboardHook hook, Action<string> prepare)
    {
        _post = post;
        _hook = hook;
        _prepare = prepare;
    }

    /// <summary>界面线程调用：把设置页或启动时读到的值接上。</summary>
    public void Configure(
        AppSettings settings,
        string apiKey,
        MicrosoftTranslateCredential? microsoft = null,
        XfyunTranslateCredential? xfyun = null)
    {
        _enabled = settings.TranslateEnabled;
        _screenshotKey = _enabled ? settings.TranslateScreenshotKey : KeyBinding.None;
        _windowKey = _enabled ? settings.TranslateWindowKey : KeyBinding.None;
        _target = settings.TranslateTarget;
        _overlayFontPt = TranslateLayout.ClampOverlayFontPt(settings.TranslateOverlayFontPt);
        _engine = settings.TranslateEngine;
        _textProvider = settings.TranslateTextProvider;
        _apiKey = apiKey?.Trim() ?? "";
        _microsoft = (microsoft ?? MicrosoftTranslateCredential.Empty).Clean();
        _xfyun = (xfyun ?? XfyunTranslateCredential.Empty).Clean();
    }

    /// <summary>设置里选的那一种引擎；本机翻译接口没指定 engine 时用它。</summary>
    internal TranslateChoice DefaultChoice => TranslateEngineChoices.ChoiceOf(_engine, _textProvider);

    /// <summary>按当前设置选的引擎看凭据还缺什么；齐了返回空串。</summary>
    internal string MissingCredentialNotice() => MissingCredentialNoticeFor(DefaultChoice);

    /// <summary>看某一种引擎的凭据还缺什么；齐了返回空串。翻译窗口、截图翻译启动前的检查共用。</summary>
    internal string MissingCredentialNoticeFor(TranslateChoice choice)
    {
        var provider = TranslateEngineChoices.ProviderOf(choice);
        return provider is null
            ? (_apiKey.Length == 0 ? MissingKeyNotice : "")
            : TextTranslateRouter.MissingCredentialNotice(provider.Value, _microsoft, _xfyun);
    }

    /// <summary>当前翻译快捷键里有没有生效的「Alt 不带 Ctrl」组合键；钩子据此决定是否先把物理 Alt 扣住。</summary>
    internal bool UsesPlainAltShortcut => _screenshotKey.IsPlainAltCombo || _windowKey.IsPlainAltCombo;

    internal bool UsesShiftedPlainAltShortcut =>
        _screenshotKey.IsShiftedPlainAltCombo || _windowKey.IsShiftedPlainAltCombo;

    /// <summary>钩子线程调用：返回 true 表示这个 keydown 被翻译的快捷键吞掉。</summary>
    public bool OnKeyDown(KeyEvent key)
    {
        if (_screenshotKey.IsCombo && _screenshotKey.Matches(key.Vk, key.Ctrl, key.Alt, key.Shift))
        {
            if (TryArm(key.Vk))
            {
                _post(BeginScreenshot);
            }

            return true;
        }

        if (_windowKey.IsCombo && _windowKey.Matches(key.Vk, key.Ctrl, key.Alt, key.Shift))
        {
            if (TryArm(key.Vk))
            {
                _post(ShowWindow);
            }

            return true;
        }

        return false;
    }

    // 返回 true 表示这一下是新的按下、该派活；false 是按住不放的自动连发。
    private bool TryArm(uint vk)
    {
        var now = Clock();
        if (_heldVk == vk && now - _heldDownAt < LowLevelKeyboardHook.RepeatGapMs)
        {
            _heldDownAt = now;
            return false;
        }

        _heldVk = vk;
        _heldDownAt = now;
        return true;
    }

    /// <summary>钩子线程调用：按着的快捷键松开，允许下次再触发。</summary>
    public void OnKeyUp(KeyEvent key)
    {
        if (key.Vk == _heldVk)
        {
            _heldVk = 0;
        }
    }

    /// <summary>开始一次截图翻译：拍下整个桌面，弹出框选层。托盘菜单和快捷键都走这里。</summary>
    public void BeginScreenshot()
    {
        if (_disposed || _overlay is not null)
        {
            return;
        }

        _prepare("打开截图翻译");
        var missing = MissingCredentialNotice();
        if (missing.Length > 0)
        {
            TranslateLog.Write("截图翻译失败：没有填齐翻译凭据");
            ShowNotice(missing, error: true, anchor: null);
            return;
        }

        Bitmap shot;
        try
        {
            shot = ScreenCapture.CaptureVirtualScreen();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ExternalException)
        {
            TranslateLog.Write($"截图翻译失败：截屏出错 {ex.Message}");
            ShowNotice($"截屏失败：{ex.Message}", error: true, anchor: null);
            return;
        }

        var overlay = new ScreenshotOverlayForm(shot, SystemInformation.VirtualScreen);
        _overlay = overlay;
        _overlayShot = shot;
        _overlayHandle = overlay.Handle;
        _hook.AddPassThrough(_overlayHandle);
        overlay.Selected += region => OnOverlaySelected(overlay, region);
        overlay.Cancelled += () => EndOverlay(overlay, close: true);
        overlay.FormClosed += (_, _) => EndOverlay(overlay, close: false);
        overlay.Show();
    }

    /// <summary>弹出翻译窗口。托盘菜单和快捷键都走这里。</summary>
    public void ShowWindow()
    {
        if (_disposed)
        {
            return;
        }

        _prepare("打开翻译窗口");
        if (_window is not null && !_window.IsDisposed)
        {
            Present(_window);
            return;
        }

        var form = new TranslateForm(_target, TranslateEngineChoices.ChoiceOf(_engine, _textProvider), TranslateWithChoiceAsync);
        _window = form;
        form.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_window, form))
            {
                _window = null;
            }
        };
        Present(form);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pendingShot?.Cancel();
        _pendingShot = null;
        if (_overlay is not null)
        {
            EndOverlay(_overlay, close: true);
        }

        CloseResultOverlay();
        CloseNotice();
        _window?.Close();
        _window = null;
    }

    /// <summary>本机翻译接口的入口：按指定引擎翻译一段文字，日志场景记作「翻译 API」。</summary>
    internal Task<TranslateOutcome> TranslateForApiAsync(TranslateChoice choice, string text, string target, CancellationToken ct) =>
        TranslateChoiceAsync(choice, text, target, "翻译 API", null, ct);

    private Task<TranslateOutcome> TranslateWithChoiceAsync(
        TranslateChoice choice,
        string text,
        string target,
        IProgress<string>? progress,
        CancellationToken ct) =>
        TranslateChoiceAsync(choice, text, target, "翻译窗口", progress, ct);

    private async Task<TranslateOutcome> TranslateChoiceAsync(
        TranslateChoice choice,
        string text,
        string target,
        string scene,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var missing = MissingCredentialNoticeFor(choice);
        if (missing.Length > 0)
        {
            throw new TranslateException("", missing);
        }

        var provider = TranslateEngineChoices.ProviderOf(choice);
        if (provider is null)
        {
            return await DoubaoTranslateClient.TranslateTextAsync(text, target, _apiKey, scene, ct, progress);
        }

        return await TextTranslateRouter.TranslateAsync(provider.Value, text, target, _microsoft, _xfyun, scene, ct, progress);
    }

    private void OnOverlaySelected(ScreenshotOverlayForm overlay, Rectangle region)
    {
        var shot = _overlayShot;
        Bitmap? crop = null;
        if (shot is not null)
        {
            var bounded = Rectangle.Intersect(region, new Rectangle(Point.Empty, shot.Size));
            if (bounded.Width > 0 && bounded.Height > 0)
            {
                crop = shot.Clone(bounded, PixelFormat.Format32bppArgb);
            }
        }

        var screenRegion = overlay.RectangleToScreen(region);
        EndOverlay(overlay, close: true);
        if (crop is not null)
        {
            _ = RunScreenshotTranslationAsync(crop, screenRegion);
        }
    }

    private void EndOverlay(ScreenshotOverlayForm overlay, bool close)
    {
        if (!ReferenceEquals(_overlay, overlay))
        {
            return;
        }

        _overlay = null;
        _hook.RemovePassThrough(_overlayHandle);
        _overlayHandle = 0;
        var shot = _overlayShot;
        _overlayShot = null;
        shot?.Dispose();
        if (close)
        {
            overlay.Close();
        }

        if (!overlay.IsDisposed)
        {
            overlay.Dispose();
        }
    }

    private async Task RunScreenshotTranslationAsync(Bitmap crop, Rectangle screenRegion)
    {
        _pendingShot?.Cancel();
        var cts = new CancellationTokenSource();
        _pendingShot = cts;
        CloseResultOverlay();
        var engineNote = _engine == TranslateEngine.Doubao
            ? $"发给 {TranslateProtocol.VisionModel}"
            : $"本机 OCR + {TextTranslateRouter.ProviderName(_textProvider)}";
        TranslateLog.Write($"截图翻译：框选 {crop.Width}×{crop.Height}，最小字号 {_overlayFontPt}pt，{engineNote}");
        Bitmap? owned = crop;
        TranslateOverlayForm? overlay = null;

        try
        {
            // 模型返回前先把选区清空成采样背景色并显示等待环，取代原来的「正在翻译…」白色提示条。
            overlay = new TranslateOverlayForm(crop, screenRegion, [], _overlayFontPt, waiting: true, ownsCrop: false);
            var handle = overlay.Handle;
            _hook.AddPassThrough(handle);
            _resultOverlay = overlay;
            _resultOverlayHandle = handle;
            overlay.FormClosed += (_, _) =>
            {
                EndResultOverlay(overlay, close: false);
                if (ReferenceEquals(_pendingShot, cts))
                {
                    cts.Cancel();
                }
            };
            overlay.Show();

            Action<TranslateWaitProgress> onProgress = update => _post(() =>
            {
                if (ReferenceEquals(_resultOverlay, overlay) && overlay is { IsDisposed: false })
                {
                    overlay.SetWaitingProgress(update);
                }
            });
            var blocks = await Task.Run(
                () => _engine == TranslateEngine.Doubao
                    ? DoubaoTranslateClient.TranslateScreenshotAsync(crop, _target, _apiKey, cts.Token, onProgress)
                    : LocalOcrTranslateClient.TranslateScreenshotAsync(crop, _target, _textProvider, _microsoft, _xfyun, cts.Token, onProgress),
                cts.Token);
            if (!ReferenceEquals(_pendingShot, cts) || overlay.IsDisposed)
            {
                return;
            }

            var single = TranslateLayout.SingleBlock(blocks, crop.Size);
            if (single is null)
            {
                TranslateLog.Write(
                    $"截图翻译：模型返回 {blocks.Count} 块，没有可画的"
                    + $"（target={_target}；{TranslateLayout.DescribeUndrawable(blocks, crop.Size)}）");
                // 没有可翻文字也是直接在这一块里提示，不另弹提示条；错误态不依赖裁图，finally 里照常释放。
                overlay.ShowError("没有找到需要翻译的文字：可能已经是目标语言，或者文字框太小了。");
                return;
            }

            // 等整次翻译完成后在同一结果层上原地换成译文：等待环停掉，选区不闪回原文。
            overlay.UpdateDrawable([single]);
            overlay.TakeCropOwnership();
            owned = null;
            TranslateLog.Write($"截图翻译：整选区一次显示，字号 {overlay.FittedFontPt}pt（最小字号 {_overlayFontPt}pt）");
        }
        catch (OperationCanceledException)
        {
            // 被新的一次截图翻译、用户关掉等待层或退出顶掉了
        }
        catch (TranslateException ex)
        {
            if (ReferenceEquals(_pendingShot, cts))
            {
                ShowOverlayError(overlay, ex.Message, screenRegion);
            }
        }
        catch (Exception ex)
        {
            TranslateLog.Write($"截图翻译：意外出错 {ex.GetType().Name} {ex.Message}");
            if (ReferenceEquals(_pendingShot, cts))
            {
                ShowOverlayError(overlay, $"翻译失败：{ex.Message}", screenRegion);
            }
        }
        finally
        {
            owned?.Dispose();
            if (ReferenceEquals(_pendingShot, cts))
            {
                _pendingShot = null;
            }

            cts.Dispose();
        }
    }

    private void ShowOverlayError(TranslateOverlayForm? overlay, string message, Rectangle screenRegion)
    {
        if (overlay is { IsDisposed: false })
        {
            overlay.ShowError(message);
            return;
        }

        // 等待层都还没建出来（构造前就失败）才退回提示条；用户自己关掉等待层则不再弹东西。
        if (overlay is null)
        {
            ShowNotice(message, error: true, screenRegion);
        }
    }

    private void CloseResultOverlay() => EndResultOverlay(_resultOverlay, close: true);

    private void EndResultOverlay(TranslateOverlayForm? overlay, bool close)
    {
        if (overlay is null || !ReferenceEquals(_resultOverlay, overlay))
        {
            return;
        }

        _resultOverlay = null;
        _hook.RemovePassThrough(_resultOverlayHandle);
        _resultOverlayHandle = 0;
        if (close)
        {
            overlay.Close();
        }

        if (!overlay.IsDisposed)
        {
            overlay.Dispose();
        }
    }

    private void ShowNotice(string message, bool error, Rectangle? anchor)
    {
        CloseNotice();
        var form = new TranslateNoticeForm(message, error, anchor);
        var handle = form.Handle;
        _hook.AddPassThrough(handle);
        _notice = form;
        _noticeHandle = handle;
        form.FormClosed += (_, _) => EndNotice(form, close: false);
        form.Show();
    }

    private void CloseNotice() => EndNotice(_notice, close: true);

    private void EndNotice(TranslateNoticeForm? form, bool close)
    {
        if (form is null || !ReferenceEquals(_notice, form))
        {
            return;
        }

        _notice = null;
        _hook.RemovePassThrough(_noticeHandle);
        _noticeHandle = 0;
        if (close)
        {
            form.Close();
        }

        if (!form.IsDisposed)
        {
            form.Dispose();
        }
    }

    private static void Present(Form form)
    {
        if (!form.Visible)
        {
            form.Show();
        }

        WindowFocus.Force(form);
    }
}
