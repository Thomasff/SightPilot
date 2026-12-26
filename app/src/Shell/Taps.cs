namespace SightPilot.Shell;

/// <summary>Tells a double tap of one modifier key from everything else done with it. Knows nothing about Windows, so
/// it can be tested with a list of keys.</summary>
public class DoubleTap(Keys left, Keys right) {
    const uint LongestPress = 350, LongestGap = 500;   // milliseconds; the gap is from press to press

    readonly HashSet<Keys> down = [];   // which sides are down, whether or not they count
    Keys tapping;                       // the side whose press may become a tap
    uint pressed;                       // when it went down
    uint? first;                        // when the first of the two taps went down

    /// <summary>Between the first press and the end, when a mouse button would mean it is no double tap.</summary>
    public bool Watching => tapping != Keys.None || first is not null;

    /// <summary>Pressed for the second time, and still down.</summary>
    public bool Second => tapping != Keys.None && first is not null;

    public bool IsMine(Keys key) => key == left || key == right;

    /// <param name="alone">No other key was down at that moment.</param>
    /// <param name="time">Milliseconds; may wrap around.</param>
    /// <returns>True when this completes a double tap.</returns>
    public bool Key(Keys key, bool isDown, bool alone, uint time) {
        if (!IsMine(key)) {
            Reset();
            return false;
        }
        if (isDown) {
            if (!down.Add(key)) return false;   // repeating
            Expire(time);
            if (tapping != Keys.None || !alone) Reset();
            else (tapping, pressed) = (key, time);
            return false;
        }
        down.Remove(key);
        if (key != tapping) return false;
        tapping = Keys.None;
        if (time - pressed > LongestPress) {
            first = null;
            return false;
        }
        bool second = first is not null;
        first = second ? null : pressed;
        return second;
    }

    /// <summary>Another key or a mouse button came in between.</summary>
    public void Reset() => (tapping, first) = (Keys.None, null);

    /// <summary>Forgets a first tap that is too old for a second one.</summary>
    public void Expire(uint time) {
        if (tapping == Keys.None && first is { } f && time - f > LongestGap) first = null;
    }
}

/// <summary>Tells one key held by itself from the same key used with others. The second press of a double tap can be held
/// just as well. Like DoubleTap, it knows nothing about Windows; the caller sees to the time.</summary>
public class HeldKey(Keys mine) {
    public const int After = 400;   // milliseconds

    public enum Change { None, Wait, Forget, End, Cancel }

    Keys down;   // the one of those that is down, whether or not it counts

    /// <summary>Pressed alone, and nothing else came in between so far.</summary>
    public bool Waiting { get; private set; }

    /// <summary>Held long enough, and still held.</summary>
    public bool Held { get; private set; }

    /// <param name="alone">No other key was down at that moment.</param>
    /// <param name="second">It is the second press of a double tap.</param>
    /// <returns>Wait: call <see cref="Due"/> after that time. Forget: no need any more. End and Cancel: it was held, and
    /// was let go or another key was pressed.</returns>
    public Change Key(Keys key, bool isDown, bool alone, bool second = false) {
        if (isDown && key == down) return Change.None;   // repeating
        if (isDown && down == Keys.None && (key == mine || second)) {
            down = key;
            Waiting = alone;
            return alone ? Change.Wait : Change.None;
        }
        if (key != down) return isDown ? Spoil() : Change.None;
        down = Keys.None;
        var was = Held ? Change.End : Waiting ? Change.Forget : Change.None;
        Waiting = Held = false;
        return was;
    }

    /// <returns>True when it counts as held from now on.</returns>
    public bool Due() {
        if (!Waiting) return false;
        (Waiting, Held) = (false, true);
        return true;
    }

    /// <summary>Another key was pressed, or a mouse button before it counted.</summary>
    public Change Spoil() {
        var was = Held ? Change.Cancel : Waiting ? Change.Forget : Change.None;
        Waiting = Held = false;
        return was;
    }
}

/// <summary>Two presses of Esc within 0.6 seconds, with no other key between them.</summary>
public class DoubleEsc {
    const uint Within = 600;
    uint? first;
    bool down;

    public bool Key(Keys key, bool isDown, uint time) {
        if (key != Keys.Escape) {
            if (isDown) first = null;
            return false;
        }
        if (!isDown || down) {
            down = isDown;
            return false;
        }
        down = true;
        if (first is { } f && time - f <= Within) {
            first = null;
            return true;
        }
        first = time;
        return false;
    }
}

/// <summary>A key combination as the settings write it: "Ctrl+Alt+K". SettingsStore checks them before saving.</summary>
public readonly record struct Combo(uint Modifiers, Keys Key) {
    public static Combo? Parse(string text) {
        uint modifiers = 0;
        string[] parts = text.Split('+');
        foreach (string part in parts[..^1]) {
            uint m = part switch { "Alt" => 1, "Ctrl" => 2, "Shift" => 4, _ => 0u };
            if (m == 0) return null;
            modifiers |= m;
        }
        string name = parts[^1];
        if (name.Length == 1 && char.IsAsciiDigit(name[0])) name = "D" + name;
        return !char.IsAsciiDigit(name.FirstOrDefault('0')) && Enum.TryParse(name, out Keys key) && Enum.IsDefined(key) && (key & Keys.Modifiers) == 0
            ? new(modifiers, key) : null;
    }
}
