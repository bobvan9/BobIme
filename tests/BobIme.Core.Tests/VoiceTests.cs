using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BobIme.Shell;
using BobIme.Shell.Interop;
using BobIme.Shell.Speech;

namespace BobIme.Core.Tests;

/// <summary>语音输入里不靠麦克风、不需要联网的那几块：凭证文件、分帧协议、触发键状态机。</summary>
public class VoiceTests
{
    private const uint LCtrl = 0xA2;
    private const uint LAlt = 0xA4;
    private const uint RAlt = 0xA5;
    private const uint Esc = 0x1B;
    private const uint F2 = 0x71;
    private const uint K = 0x4B;

    // ---- 凭证文件 ----

    [Fact]
    public void Credential_RoundTripsAndTrims()
    {
        var path = TempFile();
        try
        {
            VoiceCredential.Save("  sk-abc123 \n", path);
            Assert.Equal("sk-abc123", VoiceCredential.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Credential_SavingEmpty_DeletesTheFile()
    {
        var path = TempFile();
        VoiceCredential.Save("sk-abc", path);
        Assert.True(File.Exists(path));

        VoiceCredential.Save("   ", path);
        Assert.False(File.Exists(path));
        Assert.Equal("", VoiceCredential.Load(path));
    }

    [Fact]
    public void Credential_MissingFile_LoadsAsEmpty() => Assert.Equal("", VoiceCredential.Load(TempFile()));

    [Fact]
    public void Credential_FileLivesBesideTheSettingsButNotInIt() =>
        Assert.NotEqual(AppSettings.FilePath, VoiceCredential.FilePath);

    // ---- 语音日志 ----

    [Fact]
    public void Log_AppendsTimestampedLines()
    {
        var path = TempLogFile();
        try
        {
            VoiceLog.Append(path, "第一行", new DateTime(2026, 12, 18, 9, 5, 3, 7));
            VoiceLog.Append(path, "第二行", new DateTime(2026, 12, 18, 9, 5, 4, 10));

            Assert.Equal(
                "2026-12-18 09:05:03.007 第一行" + Environment.NewLine + "2026-12-18 09:05:04.010 第二行" + Environment.NewLine,
                File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Log_OverSize_RotatesOldFile()
    {
        var path = TempLogFile();
        var old = Path.ChangeExtension(path, ".old.log");
        try
        {
            File.WriteAllText(path, new string('x', (int)VoiceLog.MaxBytes + 1));
            VoiceLog.Append(path, "新的", new DateTime(2026, 12, 18, 9, 5, 3));

            Assert.True(File.Exists(old));
            Assert.DoesNotContain("新的", File.ReadAllText(old));
            Assert.Equal("2026-12-18 09:05:03.000 新的" + Environment.NewLine, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
            File.Delete(old);
        }
    }

    [Fact]
    public void Log_Clip_CollapsesNewlinesAndShortensLongText()
    {
        Assert.Equal("a b", VoiceLog.Clip("a\r\nb"));
        Assert.Equal(new string('字', 80) + "…", VoiceLog.Clip(new string('字', 81)));
    }

    [Fact]
    public void LogPathFor_AddsTheDayToTheFileName() =>
        Assert.Equal("voice-2026-12-19.log", Path.GetFileName(VoiceLog.FilePathFor(new DateTime(2026, 12, 19))));

    [Fact]
    public void DatedLog_WritesOneFilePerDayAndRotatesOverflowWithinTheDay()
    {
        var dir = TempLogDir();
        try
        {
            var basePath = Path.Combine(dir, "voice.log");
            FileLog.AppendDated(basePath, 1000, keepDays: 7, "第一行", new DateTime(2026, 12, 18, 9, 5, 3, 7));
            FileLog.AppendDated(basePath, 1000, keepDays: 7, "第二行", new DateTime(2026, 12, 19, 9, 5, 4, 10));

            var day1 = Path.Combine(dir, "voice-2026-12-18.log");
            var day2 = Path.Combine(dir, "voice-2026-12-19.log");
            Assert.Equal("2026-12-18 09:05:03.007 第一行" + Environment.NewLine, File.ReadAllText(day1));
            Assert.Equal("2026-12-19 09:05:04.010 第二行" + Environment.NewLine, File.ReadAllText(day2));

            File.WriteAllText(day2, new string('x', 100));
            FileLog.AppendDated(basePath, 50, keepDays: 7, "新的", new DateTime(2026, 12, 19, 9, 5, 5));

            var old = Path.Combine(dir, "voice-2026-12-19.old.log");
            Assert.True(File.Exists(old));
            Assert.DoesNotContain("新的", File.ReadAllText(old));
            Assert.Equal("2026-12-19 09:05:05.000 新的" + Environment.NewLine, File.ReadAllText(day2));
            Assert.True(File.Exists(day1));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DatedLog_OnNewDayFile_DeletesLogsOutsideKeepDaysButKeepsOtherFiles()
    {
        var dir = TempLogDir();
        try
        {
            var basePath = Path.Combine(dir, "translate.log");
            string InDir(string name) => Path.Combine(dir, name);
            File.WriteAllText(InDir("translate-2026-12-15.log"), "old");
            File.WriteAllText(InDir("translate-2026-12-16.log"), "old");
            File.WriteAllText(InDir("translate-2026-12-16.old.log"), "old");
            File.WriteAllText(InDir("translate-2026-12-17.log"), "keep");
            File.WriteAllText(InDir("voice-2026-12-16.log"), "other log");
            File.WriteAllText(InDir("translate-key.txt"), "key");

            FileLog.AppendDated(basePath, 1000, keepDays: 3, "新的", new DateTime(2026, 12, 19, 9, 0, 0));

            Assert.False(File.Exists(InDir("translate-2026-12-15.log")));
            Assert.False(File.Exists(InDir("translate-2026-12-16.log")));
            Assert.False(File.Exists(InDir("translate-2026-12-16.old.log")));
            Assert.True(File.Exists(InDir("translate-2026-12-17.log")));
            Assert.True(File.Exists(InDir("translate-2026-12-19.log")));
            Assert.True(File.Exists(InDir("voice-2026-12-16.log")));
            Assert.True(File.Exists(InDir("translate-key.txt")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---- 请求体 ----

    [Fact]
    public void RequestJson_WholeSentence_CarriesFormatAndSmoothingFlag()
    {
        using var doc = JsonDocument.Parse(AsrProtocol.BuildRequestJson(live: false, smooth: true));
        var root = doc.RootElement;
        Assert.Equal("bobime", root.GetProperty("user").GetProperty("uid").GetString());

        var audio = root.GetProperty("audio");
        Assert.Equal("pcm", audio.GetProperty("format").GetString());
        Assert.Equal("raw", audio.GetProperty("codec").GetString());
        Assert.Equal(16000, audio.GetProperty("rate").GetInt32());
        Assert.Equal(16, audio.GetProperty("bits").GetInt32());
        Assert.Equal(1, audio.GetProperty("channel").GetInt32());

        var request = root.GetProperty("request");
        Assert.Equal("bigmodel", request.GetProperty("model_name").GetString());
        Assert.True(request.GetProperty("enable_itn").GetBoolean());
        Assert.True(request.GetProperty("enable_punc").GetBoolean());
        Assert.True(request.GetProperty("enable_ddc").GetBoolean());
        Assert.True(request.GetProperty("show_utterances").GetBoolean());
        Assert.False(request.TryGetProperty("enable_nonstream", out _));
        Assert.False(request.TryGetProperty("result_type", out _));
    }

    [Fact]
    public void RequestJson_Live_AddsNonstreamAndFullResultButKeepsSmoothingOffWhenUnchecked()
    {
        using var doc = JsonDocument.Parse(AsrProtocol.BuildRequestJson(live: true, smooth: false));
        var request = doc.RootElement.GetProperty("request");

        Assert.False(request.GetProperty("enable_ddc").GetBoolean());
        Assert.True(request.GetProperty("enable_nonstream").GetBoolean());
        Assert.Equal("full", request.GetProperty("result_type").GetString());
    }

    // ---- 上行分帧 ----

    [Fact]
    public void FullClientRequest_IsGzippedJsonWithPositiveSequence()
    {
        const string json = """{"request":{"model_name":"bigmodel"}}""";
        var frame = AsrProtocol.BuildFullClientRequest(json, 1);

        Assert.Equal(0x11, frame[0]);
        Assert.Equal(0x11, frame[1]); // 0b0001 full client request | 0b0001 positive sequence
        Assert.Equal(0x11, frame[2]); // 0b0001 json | 0b0001 gzip
        Assert.Equal(0, frame[3]);
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(4)));
        Assert.Equal(frame.Length - 12, BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(8)));
        Assert.Equal(0x1F, frame[12]);
        Assert.Equal(0x8B, frame[13]);
        Assert.Equal(json, Encoding.UTF8.GetString(Gunzip(frame.AsSpan(12))));
    }

    [Fact]
    public void AudioPacket_CarriesGzippedPcmAndFlagsTheLastOne()
    {
        byte[] pcm = [1, 2, 3, 4, 5];
        var middle = AsrProtocol.BuildAudioPacket(pcm, 7, last: false);
        Assert.Equal(0x21, middle[1]); // 0b0010 audio-only | 0b0001 positive sequence
        Assert.Equal(0x01, middle[2]); // 无声明的序列化 | gzip
        Assert.Equal(7, BinaryPrimitives.ReadInt32BigEndian(middle.AsSpan(4)));
        Assert.Equal(pcm, Gunzip(middle.AsSpan(12)));

        var last = AsrProtocol.BuildAudioPacket(pcm, 7, last: true);
        Assert.Equal(0x23, last[1]); // 末包 | 0b0011 negative sequence
        Assert.Equal(-7, BinaryPrimitives.ReadInt32BigEndian(last.AsSpan(4)));
        Assert.Equal(pcm, Gunzip(last.AsSpan(12)));
    }

    // ---- 下行解析 ----

    [Fact]
    public void Parse_PlainResultObject_ReadsTextUtterancesAndLastFlag()
    {
        var frame = ServerFrame(
            """{"audio_info":{"duration":1000},"result":{"text":"你好","utterances":[{"definite":true,"text":"你好。"},{"definite":false,"text":"世界"}]}}""",
            sequence: 1);

        var update = AsrProtocol.Parse(frame);

        Assert.False(update.IsLast);
        Assert.Equal("你好", update.Text);
        Assert.Equal(2, update.Utterances.Count);
        Assert.Equal(new AsrUtterance(true, "你好。"), update.Utterances[0]);
        Assert.Equal(new AsrUtterance(false, "世界"), update.Utterances[1]);
    }

    [Fact]
    public void Parse_GzippedResultArrayLastPacket_ConcatenatesItems()
    {
        var frame = ServerFrame(
            """{"audio_info":{"duration":1000},"result":[{"text":"第一句。","utterances":[{"definite":true,"text":"第一句。"}]},{"text":"第二句"}]}""",
            gzip: true,
            sequence: 3,
            last: true);

        var update = AsrProtocol.Parse(frame);

        Assert.True(update.IsLast);
        Assert.Equal("第一句。第二句", update.Text);
        Assert.Single(update.Utterances);
        Assert.Equal("第一句。", update.Utterances[0].Text);
    }

    [Fact]
    public void Parse_FrameWithoutSequence_StillReadsPayload()
    {
        var frame = ServerFrame(
            """{"result":{"text":"好","utterances":[]}}""",
            sequence: null,
            last: true);

        var update = AsrProtocol.Parse(frame);

        Assert.True(update.IsLast);
        Assert.Equal("好", update.Text);
        Assert.Empty(update.Utterances);
    }

    [Fact]
    public void Parse_IntermediateFrameWithoutResult_IsEmptyAndNotLast()
    {
        var frame = ServerFrame("""{"audio_info":{"duration":500}}""", sequence: 2);

        var update = AsrProtocol.Parse(frame);

        Assert.False(update.IsLast);
        Assert.Equal("", update.Text);
        Assert.Empty(update.Utterances);
    }

    [Fact]
    public void Parse_ItemWithBlankText_FallsBackToItsUtterances()
    {
        var frame = ServerFrame(
            """{"result":{"text":"","utterances":[{"definite":true,"text":"甲"},{"definite":true,"text":"乙"}]}}""",
            sequence: 2);

        var update = AsrProtocol.Parse(frame);

        Assert.Equal("甲乙", update.Text);
    }

    [Fact]
    public void Parse_ServerErrorFrame_BecomesAsrExceptionWithCode()
    {
        var frame = ErrorFrame(45000001, """{"error":"invalid params"}""");

        var error = Assert.Throws<AsrException>(() => AsrProtocol.Parse(frame));

        Assert.Equal(45000001, error.Code);
        Assert.Contains("请求参数不对", error.Message);
        Assert.Contains("invalid params", error.Message);
    }

    [Fact]
    public void Parse_NonZeroCodeInResponse_BecomesAsrException()
    {
        var frame = ServerFrame("""{"code":55000031,"message":"busy"}""", sequence: 1);

        var error = Assert.Throws<AsrException>(() => AsrProtocol.Parse(frame));

        Assert.Equal(55000031, error.Code);
        Assert.Contains("正忙", error.Message);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x11 })]
    [InlineData(new byte[] { 0x11, 0x90, 0x10, 0x00, 0x00, 0x00, 0x00, 0x10, 0x01 })]
    public void Parse_TruncatedOrBogusFrame_IsReportedAsUnreadable(byte[] frame)
    {
        var error = Assert.Throws<AsrException>(() => AsrProtocol.Parse(frame));

        Assert.Equal(0, error.Code);
        Assert.Contains("看不懂", error.Message);
    }

    [Fact]
    public void Parse_GarbagePayload_IsReportedAsUnreadable()
    {
        var frame = ServerFrame("not json at all", sequence: 1);
        var error = Assert.Throws<AsrException>(() => AsrProtocol.Parse(frame));
        Assert.Equal(0, error.Code);

        // 压缩位写着 gzip，内容却不是 gzip。
        var badGzip = ServerFrame("not json at all", gzip: false, sequence: 1);
        badGzip[2] = 0x11;
        Assert.Equal(0, Assert.Throws<AsrException>(() => AsrProtocol.Parse(badGzip)).Code);
    }

    // ---- 错误码翻译 ----

    [Theory]
    [InlineData(45000002, "没有录到声音")]
    [InlineData(45000081, "超时")]
    [InlineData(45000151, "音频格式不对")]
    [InlineData(55000031, "正忙")]
    [InlineData(55000123, "内部出错")]
    public void ErrorCode_HasAChineseHint(int code, string expected) =>
        Assert.Contains(expected, AsrErrors.Describe(code));

    [Fact]
    public void ErrorHint_AppendsShortDetailButDropsLongOrBlank()
    {
        Assert.Equal("豆包语音识别失败", AsrErrors.Describe(12345));
        Assert.Contains("（细节）", AsrErrors.Describe(12345, " 细节 "));
        Assert.DoesNotContain("（", AsrErrors.Describe(12345, new string('x', 121)));
        Assert.DoesNotContain("（", AsrErrors.Describe(12345, "   "));
    }

    [Theory]
    [InlineData(401, "API Key")]
    [InlineData(403, "API Key")]
    [InlineData(404, "资源")]
    [InlineData(429, "频繁")]
    [InlineData(500, "HTTP 500")]
    [InlineData(0, "网络")]
    public void ConnectStatus_IsTranslatedToAChineseHint(int status, string expected) =>
        Assert.Contains(expected, AsrErrors.DescribeConnectStatus(status));

    // ---- 触发键状态机：单敲修饰键 ----

    [Fact]
    public void TapHold_HoldsToTalkAndStopsOnRelease()
    {
        var hotkey = NewHotkey(); // 默认单敲左 Ctrl、按住说话

        var down = hotkey.OnKeyDown(Key(LCtrl));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Start), down); // 修饰键本身放行
        Assert.True(hotkey.IsRecording);

        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(LCtrl))); // 连发放行

        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Stop), hotkey.OnKeyUp(Key(LCtrl)));
        Assert.False(hotkey.IsRecording);
    }

    [Fact]
    public void TapHold_AltIsSwallowedBecauseItWouldOpenTheMenuBar()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.TapOf(LAlt);

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(LAlt)));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Stop), hotkey.OnKeyUp(Key(LAlt)));
    }

    [Fact]
    public void TapHold_AltRepeatsStaySwallowedSoTheTargetNeverSeesAHalfPress()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.TapOf(RAlt);

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(RAlt)));
        // 按住说话时 Alt 的自动连发也得吞：只把连发放出去、抬起又被钩子吞掉，
        // 目标程序就只见按下不见抬起，Alt 会一直卡着。
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(RAlt)));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Stop), hotkey.OnKeyUp(Key(RAlt)));
        Assert.False(hotkey.IsRecording);
    }

    [Fact]
    public void TapHold_CancelledAlt_StillSwallowsRepeatsUntilReleased()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.TapOf(RAlt);

        // 按住 Alt 说话时敲了别的键：这次说话作废，但 Alt 还按着，连发照吞。
        hotkey.OnKeyDown(Key(RAlt));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Cancel), hotkey.OnKeyDown(Key(0x43)));
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(RAlt)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(RAlt)));

        // Esc 取消、外部 Abort 同理。
        hotkey.OnKeyDown(Key(RAlt));
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Cancel), hotkey.OnKeyDown(Key(Esc)));
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(RAlt)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(RAlt)));

        hotkey.OnKeyDown(Key(RAlt));
        hotkey.Abort();
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(RAlt)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(RAlt)));

        // 松开以后一切复位：再按一下是全新的一次。
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(RAlt)));
    }

    [Fact]
    public void TapToggle_AltWholePressPassesThrough_SoRepeatsAreNotSwallowed()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.TapOf(RAlt);
        hotkey.Mode = VoiceTriggerMode.Toggle;

        // 按一下开始档按下就放行：目标程序见到按下，也会见到连发和抬起，不用吞。
        Assert.Equal(default, hotkey.OnKeyDown(Key(RAlt)));
        Assert.Equal(default, hotkey.OnKeyDown(Key(RAlt)));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Start), hotkey.OnKeyUp(Key(RAlt)));
    }

    [Fact]
    public void TapHold_AnotherKeyCancelsTheTakeAndPassesThrough()
    {
        var hotkey = NewHotkey();
        hotkey.OnKeyDown(Key(LCtrl));

        // 按住 Ctrl 敲 C：C 被放出去组 Ctrl+C，这次说话作废。
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Cancel), hotkey.OnKeyDown(Key(0x43, ctrl: true)));
        Assert.False(hotkey.IsRecording);

        // 之后 Ctrl 的自动连发放行，抬起清掉记号。
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(LCtrl)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(LCtrl)));

        // 再按一下照常开始。
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(LCtrl)));
    }

    [Fact]
    public void TapToggle_TogglesOnReleaseNotOnPress()
    {
        var hotkey = NewHotkey();
        hotkey.Mode = VoiceTriggerMode.Toggle;

        // 按下不开始，抬起才算点了一下。
        Assert.Equal(default, hotkey.OnKeyDown(Key(LCtrl)));
        Assert.False(hotkey.IsRecording);
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Start), hotkey.OnKeyUp(Key(LCtrl)));
        Assert.True(hotkey.IsRecording);

        Assert.Equal(default, hotkey.OnKeyDown(Key(LCtrl)));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Stop), hotkey.OnKeyUp(Key(LCtrl)));
        Assert.False(hotkey.IsRecording);
    }

    [Fact]
    public void TapToggle_OtherKeyDuringThePressMeansAComboNotATap()
    {
        var hotkey = NewHotkey();
        hotkey.Mode = VoiceTriggerMode.Toggle;

        hotkey.OnKeyDown(Key(LCtrl));
        Assert.Equal(default, hotkey.OnKeyDown(Key(0x43, ctrl: true)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(LCtrl)));
        Assert.False(hotkey.IsRecording);
    }

    // ---- 触发键状态机：裸键和组合键 ----

    [Fact]
    public void BareKeyHold_IsSwallowedWhileHeldAndRepeatsStayQuiet()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.Combo(K);

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(K)));
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(K))); // 连发吞掉
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Stop), hotkey.OnKeyUp(Key(K)));
        Assert.False(hotkey.IsRecording);
    }

    [Fact]
    public void BareKeyHold_AnotherKeyCancelsAndItsRepeatsStaySwallowed()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.Combo(K);
        hotkey.OnKeyDown(Key(K));

        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Cancel), hotkey.OnKeyDown(Key(0x43, ctrl: true)));
        // 触发键还按着：自动连发照旧吞掉，不能当成新的一次开始。
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(K)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(K)));
        Assert.False(hotkey.IsRecording);

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(K)));
    }

    [Fact]
    public void BareKeyToggle_EveryPressTogglesAndHoldRepeatIsIgnored()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.Combo(F2);
        hotkey.Mode = VoiceTriggerMode.Toggle;

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(F2)));
        // 按住不放的自动连发不能当成「再按一下」。
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(F2)));
        Assert.True(hotkey.IsRecording);
        Assert.Equal(default, hotkey.OnKeyUp(Key(F2)));

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Stop), hotkey.OnKeyDown(Key(F2)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(F2)));
        Assert.False(hotkey.IsRecording);
    }

    [Fact]
    public void ComboTrigger_NeedsEveryModifierAndStillCancelsOnAnotherKey()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.Combo(0x51, ctrl: true, shift: true);

        Assert.Equal(default, hotkey.OnKeyDown(Key(0x51, ctrl: true)));
        Assert.False(hotkey.IsRecording);

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(0x51, ctrl: true, shift: true)));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Cancel), hotkey.OnKeyDown(Key(0x41)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(0x51)));
    }

    // ---- 取消、复位、异常形态 ----

    [Fact]
    public void Esc_CancelsARecordingAndIsSwallowed()
    {
        var hotkey = NewHotkey();
        hotkey.OnKeyDown(Key(LCtrl));

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Cancel), hotkey.OnKeyDown(Key(Esc)));
        Assert.False(hotkey.IsRecording);

        // 触发键还按着的连发放行，抬起以后才能重新开始。
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(LCtrl)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(LCtrl)));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(LCtrl)));
    }

    [Fact]
    public void Esc_WhenTheTriggerItselfIsEsc_IsHandledAsTheNormalTrigger()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.Combo(Esc);

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(Esc)));
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(Esc)));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Stop), hotkey.OnKeyUp(Key(Esc)));
    }

    [Fact]
    public void Esc_WhenIdle_IsNotTouched()
    {
        var hotkey = NewHotkey();

        Assert.Equal(default, hotkey.OnKeyDown(Key(Esc)));
    }

    [Fact]
    public void Abort_ResetsButRemembersTheTriggerIsStillDown()
    {
        var hotkey = NewHotkey();
        hotkey.OnKeyDown(Key(LCtrl));
        Assert.True(hotkey.IsRecording);

        hotkey.Abort();
        Assert.False(hotkey.IsRecording);

        // 触发键还按着：连发放行、不再开一段；抬起后恢复。
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.None), hotkey.OnKeyDown(Key(LCtrl)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(LCtrl)));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(LCtrl)));
    }

    [Fact]
    public void Abort_WhenIdle_DoesNothing()
    {
        var hotkey = NewHotkey();

        hotkey.Abort();

        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(LCtrl)));
    }

    [Fact]
    public void Abort_HalfPressedToggleTrigger_DoesNotStartWhenTheKeyLifts()
    {
        var hotkey = NewHotkey();
        hotkey.Mode = VoiceTriggerMode.Toggle;

        // 按一下开始档：按下还没抬起就被外部打断（比如托盘菜单弹出来），抬起不能当成点了一下开始录音。
        Assert.Equal(default, hotkey.OnKeyDown(Key(LCtrl)));
        hotkey.Abort();
        Assert.Equal(default, hotkey.OnKeyUp(Key(LCtrl)));
        Assert.False(hotkey.IsRecording);

        // 之后正常按下抬起才算数。
        Assert.Equal(default, hotkey.OnKeyDown(Key(LCtrl)));
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Start), hotkey.OnKeyUp(Key(LCtrl)));
        Assert.True(hotkey.IsRecording);
    }

    [Fact]
    public void Reset_ForgetsEvenTheKeyThatWasStillDown()
    {
        var hotkey = NewHotkey();
        hotkey.OnKeyDown(Key(LCtrl));

        hotkey.Reset();

        Assert.False(hotkey.IsRecording);
        Assert.Equal(new VoiceHotkeyResult(false, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(LCtrl)));
    }

    [Fact]
    public void ChangingTriggerOrMode_ClearsTheState()
    {
        var hotkey = NewHotkey();
        hotkey.OnKeyDown(Key(LCtrl));

        hotkey.Mode = VoiceTriggerMode.Hold;

        Assert.False(hotkey.IsRecording);
        Assert.Equal(default, hotkey.OnKeyUp(Key(LCtrl)));
    }

    [Fact]
    public void NoneTrigger_LeavesEveryKeyAlone()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.None;

        Assert.Equal(default, hotkey.OnKeyDown(Key(LCtrl)));
        Assert.Equal(default, hotkey.OnKeyUp(Key(LCtrl)));
        Assert.False(hotkey.IsRecording);
    }

    [Fact]
    public void ToggleMode_CanBeStoppedByEscAndRestartsCleanly()
    {
        var hotkey = NewHotkey();
        hotkey.Trigger = KeyBinding.Combo(F2);
        hotkey.Mode = VoiceTriggerMode.Toggle;
        hotkey.OnKeyDown(Key(F2));
        hotkey.OnKeyUp(Key(F2));
        Assert.True(hotkey.IsRecording);

        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Cancel), hotkey.OnKeyDown(Key(Esc)));
        Assert.False(hotkey.IsRecording);

        // 取消只记触发键，Esc 的抬起别把记号提前清掉。
        Assert.Equal(default, hotkey.OnKeyUp(Key(Esc)));
        Assert.Equal(new VoiceHotkeyResult(true, VoiceHotkeyAction.Start), hotkey.OnKeyDown(Key(F2)));
    }

    // ---- 音量（浮层竖条） ----

    [Fact]
    public void Level_SilenceAndEmptyAreZero()
    {
        Assert.Equal(0f, VoiceLevel.Compute(new byte[1600]));
        Assert.Equal(0f, VoiceLevel.Compute([]));
    }

    [Fact]
    public void Level_FullScaleToneClampsToOne() => Assert.Equal(1f, VoiceLevel.Compute(Sine(32767, 800)));

    [Fact]
    public void Level_GrowsWithLoudnessAndStaysInRange()
    {
        var quiet = VoiceLevel.Compute(Sine(400, 800));
        var normal = VoiceLevel.Compute(Sine(3000, 800));
        var loud = VoiceLevel.Compute(Sine(20000, 800));

        Assert.InRange(quiet, 0.01f, normal - 0.01f);
        Assert.InRange(normal, quiet + 0.01f, loud - 0.01f);
        Assert.InRange(loud, 0.5f, 1f);
    }

    [Fact]
    public void Level_IgnoresATrailingOddByte()
    {
        var pcm = Sine(3000, 800);
        var withOdd = new byte[pcm.Length + 1];
        pcm.CopyTo(withOdd, 0);
        Assert.Equal(VoiceLevel.Compute(pcm), VoiceLevel.Compute(withOdd));
    }

    // ---- 麦克风测试（设置页「测试麦克风」） ----

    [Fact]
    public void MicTest_NoBlocks_ReportsNoData()
    {
        using var test = new MicrophoneTest();
        var result = test.Finish();
        Assert.False(result.Heard);
        Assert.Contains("没收到声音数据", result.Message);
    }

    [Fact]
    public void MicTest_Silence_ReportsNoSound()
    {
        using var test = new MicrophoneTest();
        test.Record(new byte[1600]);
        var result = test.Finish();
        Assert.False(result.Heard);
        Assert.Contains("没有听到声音", result.Message);
        Assert.Contains("≤-50", result.Message);
        Assert.Contains("1600 字节", result.Detail);
    }

    [Fact]
    public void MicTest_QuietTone_ReportsTooQuiet()
    {
        using var test = new MicrophoneTest();
        test.Record(Sine(400, 800));
        var result = test.Finish();
        Assert.False(result.Heard);
        Assert.Contains("声音很小", result.Message);
        Assert.Contains("峰值", result.Message);
    }

    [Fact]
    public void MicTest_NormalVoice_ReportsHeardWithPeak()
    {
        using var test = new MicrophoneTest();
        test.Record(Sine(3000, 800));
        test.Record(new byte[1600]);
        Assert.Equal(0f, test.Level);
        var result = test.Finish();
        Assert.True(result.Heard);
        Assert.Contains("听到了声音", result.Message);
        Assert.Contains("麦克风正常", result.Message);
        Assert.Contains("平均", result.Detail);
    }

    [Fact]
    public void MicTest_FinishTwice_ReturnsSameResult()
    {
        using var test = new MicrophoneTest();
        test.Record(Sine(3000, 800));
        Assert.Same(test.Finish(), test.Finish());
    }

    // ---- 能不能启用 ----

    [Theory]
    [InlineData(true, "sk-abc", true)]
    [InlineData(true, "", false)]
    [InlineData(true, "   ", false)]
    [InlineData(true, null, false)]
    [InlineData(false, "sk-abc", false)]
    [InlineData(false, "", false)]
    public void VoiceAvailability_NeedsBothAMicrophoneAndAKey(bool hasMic, string? key, bool expected) =>
        Assert.Equal(expected, VoiceAvailability.CanEnable(hasMic, key));

    [Fact]
    public void VoiceAvailability_BlockReason_NamesWhatIsMissing()
    {
        Assert.Equal("", VoiceAvailability.BlockReason(true, "sk-abc"));
        var noMic = VoiceAvailability.BlockReason(false, "sk-abc");
        Assert.Contains("麦克风", noMic);
        Assert.DoesNotContain("API Key", noMic);
        var noKey = VoiceAvailability.BlockReason(true, "");
        Assert.Contains("API Key", noKey);
        Assert.DoesNotContain("麦克风", noKey);
        var both = VoiceAvailability.BlockReason(false, "");
        Assert.Contains("麦克风", both);
        Assert.Contains("API Key", both);
    }

    // ---- 触发键抬起丢失排查 ----

    [Fact]
    public void MissedKeyUpProbe_AutoRepeatsAreNotANewPress()
    {
        var probe = new MissedKeyUpProbe();
        Assert.False(probe.OnDown(10_000)); // 正常按下
        Assert.False(probe.OnDown(10_900)); // 首次连发延迟（系统上限 1 秒）
        Assert.False(probe.OnDown(11_300)); // 之后连发间隔（系统上限 0.4 秒）
        Assert.False(probe.OnDown(11_333));
    }

    [Fact]
    public void MissedKeyUpProbe_KeyUpThenPressAgain_IsNormal()
    {
        var probe = new MissedKeyUpProbe();
        probe.OnDown(10_000);
        probe.OnUp();
        Assert.False(probe.OnDown(60_000));
    }

    [Fact]
    public void MissedKeyUpProbe_PressAfterALongGapWithoutKeyUp_IsFlaggedOnce()
    {
        var probe = new MissedKeyUpProbe();
        Assert.False(probe.OnDown(10_000));
        // 抬起没传到钩子，隔了很久又来一下按下：这就是「第一下没反应」的那一下。
        Assert.True(probe.OnDown(70_000));
        // 这一下自己的连发不算新的按下。
        Assert.False(probe.OnDown(70_033));
        Assert.False(probe.OnDown(70_066));
    }

    [Fact]
    public void MissedKeyUpProbe_AfterFlaggedPress_KeyUpMakesTheNextPressNormal()
    {
        var probe = new MissedKeyUpProbe();
        probe.OnDown(10_000);
        Assert.True(probe.OnDown(70_000));
        probe.OnUp();
        Assert.False(probe.OnDown(71_000));
    }

    [Fact]
    public void MissedKeyUpProbe_Reset_StartsFresh()
    {
        var probe = new MissedKeyUpProbe();
        probe.OnDown(10_000);
        probe.Reset();
        Assert.False(probe.OnDown(70_000));
    }

    // ---- 工具 ----

    private static byte[] Sine(int amplitude, int samples)
    {
        var pcm = new byte[samples * 2];
        for (var i = 0; i < samples; i++)
        {
            var value = (short)(amplitude * Math.Sin(2 * Math.PI * 440 * i / 16000));
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), value);
        }

        return pcm;
    }

    private static VoiceHotkey NewHotkey() => new()
    {
        Trigger = KeyBinding.TapOf(LCtrl),
        Mode = VoiceTriggerMode.Hold,
    };

    private static KeyEvent Key(uint vk, bool ctrl = false, bool alt = false, bool shift = false) =>
        new(vk, 0, ctrl, alt, shift, false);

    private static string TempFile() =>
        Path.Combine(Path.GetTempPath(), $"bobime-voice-key-{Guid.NewGuid():N}.txt");

    private static string TempLogFile() =>
        Path.Combine(Path.GetTempPath(), $"bobime-voice-log-{Guid.NewGuid():N}.log");

    private static string TempLogDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"bobime-log-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static byte[] ServerFrame(string json, bool gzip = false, int? sequence = null, bool last = false)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        if (gzip)
        {
            payload = Gzip(payload);
        }

        using var stream = new MemoryStream();
        stream.WriteByte(0x11);
        var flags = sequence is null ? (byte)(last ? 0b0010 : 0b0000) : (byte)(last ? 0b0011 : 0b0001);
        stream.WriteByte((byte)((0b1001 << 4) | flags));
        stream.WriteByte((byte)((0b0001 << 4) | (gzip ? 0b0001 : 0)));
        stream.WriteByte(0);
        if (sequence is { } seq)
        {
            stream.Write(BigEndian(last ? -seq : seq));
        }

        stream.Write(BigEndian(payload.Length));
        stream.Write(payload);
        return stream.ToArray();
    }

    private static byte[] ErrorFrame(int code, string json)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        using var stream = new MemoryStream();
        stream.WriteByte(0x11);
        stream.WriteByte(0xF0); // 0b1111 error response | 无序号
        stream.WriteByte(0x10); // json | 不压缩
        stream.WriteByte(0);
        stream.Write(BigEndian(code));
        stream.Write(BigEndian(payload.Length));
        stream.Write(payload);
        return stream.ToArray();
    }

    private static byte[] BigEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    private static byte[] Gunzip(ReadOnlySpan<byte> data)
    {
        using var input = new MemoryStream(data.ToArray());
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
