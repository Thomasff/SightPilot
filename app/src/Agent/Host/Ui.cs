using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>Also: the third button, what it says stands on it. Yes counts once, unless its own button says otherwise.</summary>
public enum Answer { No, Yes, Also }

/// <summary>What tools need of the interface. Allow and AllowCommand block until the user answered: never on the loop.</summary>
public interface IAsk {
    Answer Allow(string kind, string title, string about, string? detail = null, string? also = null, string? yes = null);
    Answer AllowCommand(string command, string cwd, string why = "");
    /// <param name="setting">See Card.</param>
    /// <param name="does">What it does, in a sentence, "" if nobody can say.</param>
    Answer AllowCommand(string command, string cwd, string why, string? setting, string does = "") => AllowCommand(command, cwd, why);
    /// <summary>A model is looking at a command. On the loop.</summary>
    void Checking(bool on);
}

/// <summary>What one task's executor needs of the interface: host.Ui. Called on any thread. Once the task is over nothing is asked
/// or shown any more.</summary>
public interface IUi : IAsk {
    Answer Allow(Card card) => Allow(card.Kind, card.Title, card.About, card.Detail, card.Also, card.Yes);
    /// <summary>Whether messages are reviewed; else the user is asked about each.</summary>
    bool ReviewsMessages => false;
    void Notice(string text);
    void Mark(Rect? rect, string text, IReadOnlyList<Rect>? many = null);
    void Unmark();
    /// <summary>Shows a page of our own window, as Page in protocol.ts, without taking the keyboard.</summary>
    void OpenPage(string tab, string? section);
    /// <summary>Our own action must not make a mark go away as out of date.</summary>
    void HoldMarks(bool on);
    /// <summary>Has our windows taken off the points; whether they are.</summary>
    Task<bool> Way(IReadOnlyList<Spot> points);
    /// <summary>Done with a way, whatever came of it. stay: the pointer rests there.</summary>
    void Back(Task<bool> way, bool stay = false);
    /// <summary>Has our windows left out of a picture of the screen, until Seen(); whether they are.</summary>
    Task<bool> Unseen() => Task.FromResult(true);
    void Seen(Task<bool> way) { }

    // What the task works with; for whoever makes the executor.
    Shell Shell(Tools tools);
    Tools Tools();
    Crew? Crew();
    /// <summary>What to tell the model of the skills, of the user's keys and of the models in use.</summary>
    string Skills();
    /// <summary>What to tell of a window, by what it is, in that order.</summary>
    IReadOnlyList<KeyValuePair<string, string>> Guides(string app, string title);
    /// <summary>Keeps in the record of the conversation what was told of apps; null: nothing does.</summary>
    PastNotes? Notes => null;
}
