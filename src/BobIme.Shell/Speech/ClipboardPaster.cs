using System.Windows.Forms;
using BobIme.Shell.Interop;

namespace BobIme.Shell.Speech;

/// <summary>
/// 远程控制查看窗里语音上屏：先把识别文字放进本机剪贴板，等远程查看端把剪贴板同步到被控端，
/// 再注入 Ctrl+V；停一会儿后恢复原剪贴板。用定时器分步执行，不阻塞界面线程，连续几段定稿排队依次粘贴。
/// </summary>
internal sealed class ClipboardPaster : IDisposable
{
    // 本地剪贴板变了之后，远程查看端还要把它送给被控端；等同步过去再按 Ctrl+V。
    internal const int SyncDelayMs = 250;

    // 按完 Ctrl+V 等被控端读完剪贴板再恢复，免得恢复得太快把刚要粘贴的内容换掉。
    internal const int RestoreDelayMs = 400;

    private const int RetryMs = 30;
    private const int MaxModifierWaitTries = 40;

    private static readonly int[] ModifierVks = [0x10, 0x11, 0x12, 0x5B, 0x5C];

    private readonly Queue<string> _pending = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = SyncDelayMs };
    private IDataObject? _backup;
    private nint _targetWindow;
    private bool _batchOpen;
    private int _stage;
    private int _modifierWaitTries;
    private bool _disposed;

    public ClipboardPaster()
    {
        _timer.Tick += (_, _) => OnTick();
    }

    /// <summary>界面线程调用：排队粘贴一段文字。</summary>
    public void Paste(string text)
    {
        if (_disposed || text.Length == 0)
        {
            return;
        }

        _pending.Enqueue(text);
        if (_stage == 0)
        {
            StartNext();
        }
    }

    private void StartNext()
    {
        if (_pending.Count == 0)
        {
            FinishBatch();
            return;
        }

        var text = _pending.Dequeue();
        if (!_batchOpen)
        {
            CaptureClipboard();
            _targetWindow = Native.GetForegroundWindow();
            _batchOpen = true;
        }

        if (!SetClipboardText(text))
        {
            FinishBatch();
            return;
        }

        _stage = 1;
        _modifierWaitTries = 0;
        Schedule(SyncDelayMs);
    }

    private void OnTick()
    {
        _timer.Stop();
        if (_disposed)
        {
            return;
        }

        if (_stage == 1)
        {
            if (!TargetStillForeground())
            {
                VoiceLog.Write("剪贴板粘贴：前台窗口已切换，放弃这次粘贴。");
                FinishBatch();
                return;
            }

            // 等待期间用户可能又按住了修饰键，先等松开，免得 Ctrl+V 跟别的键拼在一起。
            if (ModifiersDown() && _modifierWaitTries++ < MaxModifierWaitTries)
            {
                Schedule(RetryMs);
                return;
            }

            if (!TargetStillForeground())
            {
                VoiceLog.Write("剪贴板粘贴：前台窗口已切换，放弃这次粘贴。");
                FinishBatch();
                return;
            }

            var sent = TextInserter.SendPaste();
            if (sent < 4)
            {
                VoiceLog.Write($"剪贴板粘贴：Ctrl+V 只送进 {sent}/4 个事件。");
            }

            _stage = 2;
            Schedule(RestoreDelayMs);
            return;
        }

        if (_stage == 2)
        {
            if (_pending.Count > 0)
            {
                StartNext();
                return;
            }

            FinishBatch();
        }
    }

    private void FinishBatch()
    {
        _timer.Stop();
        _stage = 0;
        _pending.Clear();
        if (!_batchOpen)
        {
            return;
        }

        _batchOpen = false;
        _targetWindow = 0;
        RestoreClipboard();
    }

    private bool TargetStillForeground() =>
        _targetWindow != 0 && Native.GetForegroundWindow() == _targetWindow;

    private static bool ModifiersDown()
    {
        foreach (var vk in ModifierVks)
        {
            if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool SetClipboardText(string text)
    {
        try
        {
            Clipboard.SetDataObject(
                new DataObject(DataFormats.UnicodeText, text), copy: true, retryTimes: 5, retryDelay: 30);
            return true;
        }
        catch (Exception ex)
        {
            VoiceLog.Write($"剪贴板粘贴：写剪贴板失败，放弃这次上屏（{ex.GetType().Name}）。");
            return false;
        }
    }

    private void CaptureClipboard()
    {
        _backup = null;
        try
        {
            var source = Clipboard.GetDataObject();
            if (source is null)
            {
                return;
            }

            var copy = new DataObject();
            foreach (var format in source.GetFormats(autoConvert: false))
            {
                try
                {
                    var data = source.GetData(format, autoConvert: false);
                    if (data is not null)
                    {
                        copy.SetData(format, autoConvert: false, data);
                    }
                }
                catch (Exception)
                {
                    // 个别格式取不出来就不备份它，别让整份备份失败。
                }
            }

            _backup = copy;
        }
        catch (Exception ex)
        {
            VoiceLog.Write($"剪贴板粘贴：原剪贴板备份失败，粘贴后不恢复（{ex.GetType().Name}）。");
        }
    }

    private void RestoreClipboard()
    {
        var backup = _backup;
        _backup = null;
        if (backup is null)
        {
            return;
        }

        try
        {
            Clipboard.SetDataObject(backup, copy: true, retryTimes: 5, retryDelay: 30);
        }
        catch (Exception ex)
        {
            VoiceLog.Write($"剪贴板粘贴：恢复原剪贴板失败（{ex.GetType().Name}）。");
        }
    }

    private void Schedule(int delayMs)
    {
        _timer.Interval = delayMs;
        _timer.Start();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
        if (_batchOpen)
        {
            _batchOpen = false;
            RestoreClipboard();
        }

        _pending.Clear();
    }
}
