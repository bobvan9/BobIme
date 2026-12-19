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
    private string _apiKey = "";

    // 钩子线程只碰这一个：按住快捷键的连发不重复触发。
    private uint _heldVk;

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
    public void Configure(AppSettings settings, string apiKey)
    {
        _enabled = settings.TranslateEnabled;
        _screenshotKey = _enabled ? settings.TranslateScreenshotKey : KeyBinding.None;
        _windowKey = _enabled ? settings.TranslateWindowKey : KeyBinding.None;
        _target = settings.TranslateTarget;
        _overlayFontPt = TranslateLayout.ClampOverlayFontPt(settings.TranslateOverlayFontPt);
        _apiKey = apiKey?.Trim() ?? "";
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
            if (_heldVk != key.Vk)
            {
                _heldVk = key.Vk;
                _post(BeginScreenshot);
            }

            return true;
        }

        if (_windowKey.IsCombo && _windowKey.Matches(key.Vk, key.Ctrl, key.Alt, key.Shift))
        {
            if (_heldVk != key.Vk)
            {
                _heldVk = key.Vk;
                _post(ShowWindow);
            }

            return true;
        }

        return false;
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
        if (_apiKey.Length == 0)
        {
            TranslateLog.Write("截图翻译失败：没有填 API Key");
            ShowNotice(MissingKeyNotice, error: true, anchor: null);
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

        var form = new TranslateForm(_target, TranslateWithKeyAsync);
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

    private async Task<TranslateOutcome> TranslateWithKeyAsync(
        string text,
        string target,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (_apiKey.Length == 0)
        {
            throw new TranslateException("", MissingKeyNotice);
        }

        return await DoubaoTranslateClient.TranslateTextAsync(text, target, _apiKey, "翻译窗口", ct, progress);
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
        ShowNotice("正在翻译…", error: false, screenRegion);
        TranslateLog.Write($"截图翻译：框选 {crop.Width}×{crop.Height}，字号 {_overlayFontPt}pt，发给 {TranslateProtocol.VisionModel}");
        Bitmap? owned = crop;
        var partial = new List<TranslateBlock>();
        var finished = false;
        var dismissed = false;

        void Apply(IReadOnlyList<TranslateBlock> blocks)
        {
            var single = TranslateLayout.SingleBlock(blocks, crop.Size);
            if (single is null)
            {
                return;
            }

            var drawable = new[] { single };
            if (_resultOverlay is { IsDisposed: false } existing)
            {
                existing.UpdateDrawable(drawable);
                return;
            }

            if (owned is null)
            {
                return;
            }

            CloseNotice();
            var overlay = new TranslateOverlayForm(crop, screenRegion, drawable, _overlayFontPt);
            owned = null;
            var handle = overlay.Handle;
            _hook.AddPassThrough(handle);
            _resultOverlay = overlay;
            _resultOverlayHandle = handle;
            overlay.FormClosed += (_, _) =>
            {
                dismissed = true;
                EndResultOverlay(overlay, close: false);
                if (!finished && ReferenceEquals(_pendingShot, cts))
                {
                    cts.Cancel();
                }
            };
            overlay.Show();
        }

        try
        {
            var blocks = await Task.Run(() => DoubaoTranslateClient.TranslateScreenshotAsync(
                crop,
                _target,
                _apiKey,
                cts.Token,
                added => _post(() =>
                {
                    if (finished || dismissed || !ReferenceEquals(_pendingShot, cts))
                    {
                        return;
                    }

                    if (owned is null && _resultOverlay is null)
                    {
                        return;
                    }

                    partial.AddRange(added);
                    Apply(partial);
                })), cts.Token);
            finished = true;
            if (!ReferenceEquals(_pendingShot, cts) || dismissed)
            {
                return;
            }

            var single = TranslateLayout.SingleBlock(blocks, crop.Size);
            if (single is null)
            {
                TranslateLog.Write(
                    $"截图翻译：模型返回 {blocks.Count} 块，没有可画的"
                    + $"（target={_target}；{TranslateLayout.DescribeUndrawable(blocks, crop.Size)}）");
                CloseResultOverlay();
                CloseNotice();
                ShowNotice("没有找到需要翻译的文字：可能已经是目标语言，或者文字框太小了。", error: true, screenRegion);
                return;
            }

            var drawable = new[] { single };
            if (_resultOverlay is { IsDisposed: false } resultOverlay)
            {
                resultOverlay.UpdateDrawable(drawable);
            }
            else if (owned is not null)
            {
                Apply(blocks);
            }
        }
        catch (OperationCanceledException)
        {
            finished = true;
            // 被新的一次截图翻译、用户关掉覆盖层或退出顶掉了
        }
        catch (TranslateException ex)
        {
            finished = true;
            if (ReferenceEquals(_pendingShot, cts))
            {
                CloseResultOverlay();
                CloseNotice();
                ShowNotice(ex.Message, error: true, screenRegion);
            }
        }
        catch (Exception ex)
        {
            finished = true;
            TranslateLog.Write($"截图翻译：意外出错 {ex.GetType().Name} {ex.Message}");
            if (ReferenceEquals(_pendingShot, cts))
            {
                CloseResultOverlay();
                CloseNotice();
                ShowNotice($"翻译失败：{ex.Message}", error: true, screenRegion);
            }
        }
        finally
        {
            finished = true;
            owned?.Dispose();
            if (ReferenceEquals(_pendingShot, cts))
            {
                _pendingShot = null;
            }

            cts.Dispose();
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
