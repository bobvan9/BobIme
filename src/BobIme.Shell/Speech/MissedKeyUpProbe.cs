namespace BobIme.Shell.Speech;

/// <summary>
/// 排查用：认出「上一次触发键的抬起没传到钩子，隔了一会儿又按了一下」。
/// 按住不放时系统连发两次 keydown 最多隔 1 秒（首次延迟上限 1 秒、之后连发间隔上限 0.4 秒），
/// 没见到抬起却隔了 1.5 秒以上才来的触发键 keydown，只能是上一次抬起丢了之后的新按下。
/// </summary>
internal sealed class MissedKeyUpProbe
{
    internal const long RepeatGapMs = 1500;

    private long _lastDownAt;
    private bool _upSeen = true;

    /// <summary>喂触发键的每一次 keydown；返回 true 表示这一下没等到上一次的抬起，是新按下。</summary>
    public bool OnDown(long now)
    {
        var missed = !_upSeen && now - _lastDownAt >= RepeatGapMs;
        _upSeen = false;
        _lastDownAt = now;
        return missed;
    }

    public void OnUp() => _upSeen = true;

    public void Reset() => _upSeen = true;
}
