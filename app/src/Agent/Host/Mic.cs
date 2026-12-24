#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;

namespace SightPilot.Agent.Host;

/// <summary>mic.Mic: the microphone, a process of its own, and what is heard. Virtual so that the tests of the host can do without it.</summary>
/// <param name="ears">The command that starts it; null: the one of the product.</param>
public class Mic {
    public Mic(Host host, string[]? ears = null) { }

    /// <summary>"talking", then "recognizing", while the user holds to talk.</summary>
    public virtual string? Held => throw new NotImplementedException();
    /// <summary>When words on their way into the box were begun.</summary>
    public virtual double? Spoken { get; set; }
    public virtual void Setup(JsonObject m) => throw new NotImplementedException();
    /// <summary>mic.anyway, mic.near, mic.talk, mic.restart</summary>
    public virtual void Handle(JsonObject m) => throw new NotImplementedException();
    public virtual void Box(bool focused, bool text) => throw new NotImplementedException();
    public virtual void Resume() => throw new NotImplementedException();
    public virtual void Forget() => throw new NotImplementedException();
    /// <summary>Has the recognizer know the names on screen.</summary>
    public virtual void Spell() => throw new NotImplementedException();
    public virtual void OnScreen(IReadOnlyList<Node> nodes, string? app) => throw new NotImplementedException();
    /// <summary>A task could not make out what was said, and it is still open whether that was for us.</summary>
    public virtual bool Doubt => throw new NotImplementedException();
    /// <summary>tell(**more)</summary>
    public virtual void Tell(params (string Key, JsonNode? Value)[] more) => throw new NotImplementedException();
    public virtual void ShowDoubt() => throw new NotImplementedException();
    public virtual Task Close() => throw new NotImplementedException();
}
