namespace PreySense.Frontend.Services;

internal enum PredatorKeyAction { Pass, Consume, Toggle }

// This machine reports the Predator key as E0 75. Acer's keyboard handler
// recognizes the E0 BREAK packet, so the matching release must be consumed
// even after a timeout or a missed press. Never store unrelated key data.
internal sealed class PredatorKeyState
{
    private const long HoldTimeoutMs = 3000;
    private long _lastDown;
    internal bool Held { get; private set; }

    internal PredatorKeyAction Handle(uint scanCode, bool extended, uint vkCode,
        bool down, bool up, long now)
    {
        if (Held && now - _lastDown > HoldTimeoutMs) Held = false;
        bool physical = extended && scanCode == 0x75;
        // Preserve the test-only virtual key and its existing release behavior.
        if (!physical && vkCode != 0xCC) return PredatorKeyAction.Pass;
        if (up)
        {
            Held = false;
            return physical ? PredatorKeyAction.Consume : PredatorKeyAction.Pass;
        }
        if (!down) return PredatorKeyAction.Pass;
        _lastDown = now;
        if (Held) return PredatorKeyAction.Consume;
        Held = true;
        return PredatorKeyAction.Toggle;
    }

    internal void Reset() => Held = false;
}
