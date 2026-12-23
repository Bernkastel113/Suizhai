namespace Suizhai.Core.Selection;

/// <summary>
/// 监测 Windows 低级鼠标钩子（WH_MOUSE_LL）是否被系统因超时或会话切换静默移除。
/// 若用户持续在普通窗口上移动鼠标（光标坐标多次变化），但钩子回调时间戳完全没有推进，
/// 则说明钩子已被系统静默摘除，需要重新安装。
/// </summary>
public sealed class HookHealthMonitor
{
    readonly int _missedThreshold;
    readonly long _cooldownMs;
    bool _initialized;
    int _lastX, _lastY;
    long _lastObservedHookTick;
    int _missedMoves;
    long _lastRecoveryTick = long.MinValue;

    public HookHealthMonitor(int missedThreshold = 2, long cooldownMs = 15_000)
    {
        _missedThreshold = Math.Max(1, missedThreshold);
        _cooldownMs = Math.Max(0, cooldownMs);
    }

    /// <summary>钩子启动或重装后重置监测状态。</summary>
    public void Reset(long currentHookTick)
    {
        _initialized = false;
        _lastObservedHookTick = currentHookTick;
        _missedMoves = 0;
    }

    /// <summary>
    /// 定期采样当前光标位置与钩子最后一次收到事件的时间戳。
    /// 返回 true 表示判定钩子已静默失效，应立即重装。
    /// </summary>
    public bool Check(int cursorX, int cursorY, long lastHookTick, long nowTick, bool skipCheck)
    {
        if (!_initialized)
        {
            _initialized = true;
            (_lastX, _lastY) = (cursorX, cursorY);
            _lastObservedHookTick = lastHookTick;
            _missedMoves = 0;
            return false;
        }

        var moved = cursorX != _lastX || cursorY != _lastY;
        (_lastX, _lastY) = (cursorX, cursorY);

        if (lastHookTick != _lastObservedHookTick)
        {
            _lastObservedHookTick = lastHookTick;
            _missedMoves = 0;
            return false;
        }

        if (!moved || skipCheck)
        {
            if (skipCheck) _missedMoves = 0;
            return false;
        }

        _missedMoves++;
        if (_missedMoves < _missedThreshold) return false;
        if (_lastRecoveryTick != long.MinValue && nowTick - _lastRecoveryTick < _cooldownMs) return false;

        _missedMoves = 0;
        _lastRecoveryTick = nowTick;
        return true;
    }
}
