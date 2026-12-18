using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using BobIme.Shell.Interop;

namespace BobIme.Shell.Translate;

/// <summary>
/// 翻译的总调度：快捷键判定在钩子线程，截图框选、调豆包、弹窗都在界面线程。
/// 两个入口：截图翻译（<see cref="BeginScreenshot"/>）和翻译窗口（<see cref="ShowWindow"/>），
/// 设置页的开关和快捷键通过 <see cref="Configure"/> 接上；托盘菜单也能直接调这两个入口。
/// 截图框选层和翻译结果窗挂到钩子的临时放行名单上：它们在前台时按键全交给窗口自己（只读窗口，不用输入法）；
/// 翻译窗口不放行，里面还要用输入法打字。
/// </summary>
internal sealed class TranslationManager : IDisposable
{
    public const string MissingKeyNotice = "还没填豆包翻译的 API Key：托盘右键 → 设置… →「翻译」页填写";

    private readonly Action<Action> _post;
    private readonly LowLevelKeyboardHook _hook;
    private readonly Action<string> _prepare;

    private bool _enabled;
    private KeyBinding _screenshotKey = KeyBinding.None;
    private KeyBinding _windowKey = KeyBinding.None;
    private string _target = TranslateProtocol.AutoTarget;
    private string _apiKey = "";

    // 钩子线程只碰这一个：按住快捷键的连发不重复触发。
    private uint _heldVk;

    private ScreenshotOverlayForm? _overlay;
    private nint _overlayHandle;
    private Bitmap? _overlayShot;
    private TranslateResultForm? _result;
    private CancellationTokenSource? _pendingShot;
    private TranslateForm? _window;
    private bool _disposed;

    /// <param name="post">把活儿派回界面线程。</param>
    /// <param name="hook">给截图框选层、翻译结果窗挂临时放行。</param>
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
        _apiKey = apiKey?.Trim() ?? "";
    }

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
            ShowError(MissingKeyNotice);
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
            ShowError($"截屏失败：{ex.Message}");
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

        _result?.Close();
        _result = null;
        _window?.Close();
        _window = null;
    }

    private async Task<TranslateOutcome> TranslateWithKeyAsync(string text, string target, CancellationToken ct)
    {
        if (_apiKey.Length == 0)
        {
            throw new TranslateException(0, MissingKeyNotice);
        }

        return await DoubaoTranslateClient.TranslateAsync(text, target, _apiKey, "翻译窗口", ct);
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

        EndOverlay(overlay, close: true);
        if (crop is not null)
        {
            _ = RunScreenshotTranslationAsync(crop);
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

    private async Task RunScreenshotTranslationAsync(Bitmap crop)
    {
        _pendingShot?.Cancel();
        var cts = new CancellationTokenSource();
        _pendingShot = cts;
        var result = EnsureResult();
        result.BeginProgress("正在识别文字…");
        Present(result);
        TranslateLog.Write($"截图翻译：框选 {crop.Width}×{crop.Height}，开始识别文字");
        try
        {
            var text = await Task.Run(() => ScreenOcr.RecognizeAsync(crop, cts.Token), cts.Token);
            if (!ReferenceEquals(_pendingShot, cts))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                TranslateLog.Write("截图翻译：没有识别到文字");
                result.ShowError("没有识别到文字：请重新框选一块带文字的区域。");
                return;
            }

            TranslateLog.Write($"截图翻译：识别出 {text.Length} 字：{TranslateLog.Clip(text)}");
            result.SetSource(text, "正在翻译…");
            var outcome = await DoubaoTranslateClient.TranslateAsync(text, _target, _apiKey, "截图翻译", cts.Token);
            if (!ReferenceEquals(_pendingShot, cts))
            {
                return;
            }

            result.ShowResult(text, outcome.Translation, $"已译成{TranslateProtocol.DisplayName(outcome.TargetLanguage)}");
        }
        catch (OperationCanceledException)
        {
            // 被新的一次截图翻译顶掉了
        }
        catch (OcrException ex)
        {
            TranslateLog.Write($"截图翻译：识别文字失败：{ex.Message}");
            result.ShowError(ex.Message);
        }
        catch (TranslateException ex)
        {
            result.ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            TranslateLog.Write($"截图翻译：意外出错 {ex.GetType().Name} {ex.Message}");
            result.ShowError($"翻译失败：{ex.Message}");
        }
        finally
        {
            crop.Dispose();
            if (ReferenceEquals(_pendingShot, cts))
            {
                _pendingShot = null;
            }

            cts.Dispose();
        }
    }

    private void ShowError(string message)
    {
        var result = EnsureResult();
        result.BeginProgress("");
        result.ShowError(message);
        Present(result);
    }

    private TranslateResultForm EnsureResult()
    {
        if (_result is not null && !_result.IsDisposed)
        {
            return _result;
        }

        var form = new TranslateResultForm();
        var handle = form.Handle;
        _hook.AddPassThrough(handle);
        form.FormClosed += (_, _) =>
        {
            _hook.RemovePassThrough(handle);
            if (ReferenceEquals(_result, form))
            {
                _result = null;
            }
        };
        _result = form;
        return form;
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
