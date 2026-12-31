namespace Artisan.GameInterop;

/// <summary>等角色忙碌結束的計時：等太久時讓呼叫端說一次。不讀遊戲狀態。</summary>
/// <remarks>
/// 兩次詢問隔超過 <see cref="IdleGapMs"/>（沒人在等了）＝上一段作廢，重新起算、可以再說一次。只在框架執行緒使用。
/// </remarks>
internal sealed class OccupiedWait
{
    internal const long NoticeMs = 5_000;

    internal const long IdleGapMs = 2_000;

    private bool waiting;
    private bool notified;
    private long since;
    private long lastAt;

    internal bool IsWaiting(long now) => waiting && now - lastAt <= IdleGapMs;

    internal void Reset() => waiting = false;

    /// <summary>忙碌中每次輪詢都呼叫；這一段等超過 <see cref="NoticeMs"/> 的那一次回 true，之後同一段不再回 true。</summary>
    internal bool ShouldNotify(long now)
    {
        if (!IsWaiting(now))
        {
            waiting = true;
            notified = false;
            since = now;
        }

        lastAt = now;
        if (notified || now - since <= NoticeMs)
            return false;

        notified = true;
        return true;
    }
}
