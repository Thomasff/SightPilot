using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>What is understood in English, whichever language the interface has.</summary>
[TestClass]
public class EnglishTest {
    [TestMethod] public void StopIsUnderstoodAsItIsHeard() {
        // Most of these are what the recognizer made of a synthetic voice, some of it in noise or with the start cut off.
        foreach (string words in (string[])["Stop.", "stop", "stop。", "STOP!", "Stop it.", "Stop! Now.", "Please stop.", "请 stop。", "Stop that.", "Stop! Stop! Stop!",
            "stop stop stop", "Just stop.", "Okay, stop.", "Okay. Stop.", "O.K. stop。", "OK，Stop。", "K stop.", "可以 stop。", "Stop, please.", "Stop right there.",
            "Stop right here.", "Hey, stop.", "A, stop.", "诶，stop。", "Stop the task.", "top now", "停。", "停.", "停止."])
            Assert.IsTrue(HostText.SaysStop(words), words);
        foreach (string words in (string[])["", ".", "Don't stop.", "Do not stop", "Never stop", "Stop the music.", "Stop playing", "Stop at row 3", "Stopped.", "Stopwatch",
            "Non-stop", "Type stop", "Stop when it is done", "Desktop", "Top row", "Up now.", "OK.", "Please", "Pause.", "Allow."])
            Assert.IsFalse(HostText.SaysStop(words), words);
    }

    [TestMethod] public void GoingOnIsUnderstood() {
        foreach (string words in (string[])["继续", "继续.", "Continue.", "continue。", "Go on.", "Keep going.", "Resume.", "Résumé."]) Assert.IsTrue(HostText.SaysGoOn(words), words);
        foreach (string words in (string[])["", "Don't continue.", "Continue with the next row", "Going on"]) Assert.IsFalse(HostText.SaysGoOn(words), words);
    }

    /// <summary>What is kept on disk or on screen under a Chinese name whatever the language.</summary>
    static readonly string[] Kept = ["偏好.md", "提案", "-自记", "必读", "显示隐藏的图标"];

    static string Bare(string text) => Kept.Aggregate(text, (t, k) => t.Replace(k, ""));
    static bool Chinese(string text) => Bare(text).Any(c => c is >= '\u3000' and <= '\u303f' and not ('【' or '】') or >= '\u4e00' and <= '\u9fff' or >= '\uff00' and <= '\uffef');

    /// <summary>All fixed texts of the core are properties, so that they follow the language.</summary>
    [TestMethod, DoNotParallelize] public void NoTextIsLeftInChinese() {
        Lang.En = true;
        try {
            var wrong = new List<string>();
            int all = 0;
            foreach (var type in typeof(Lang).Assembly.GetTypes().Where(t => !t.ContainsGenericParameters))
                foreach (var p in type.GetProperties(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)) {
                    if (p.PropertyType != typeof(string) || p.GetValue(null) is not string text) continue;
                    all++;
                    if (Chinese(text)) wrong.Add($"{type.Name}.{p.Name}: {string.Concat(Bare(text).SkipWhile(c => c < '\u3000').Take(40))}");
                }
            Assert.IsTrue(all > 60, $"{all}");
            Assert.AreEqual("", string.Join('\n', wrong));
            foreach (string act in (string[])["""{"do":"click","target":"Send"}""", """{"do":"type","text":"hi"}""", """{"do":"wait","s":2}""", """{"do":"wait","until":"gone","text":"Loading"}""",
                """{"do":"key","keys":"ctrl+c","times":2}""", """{"do":"look"}""", """{"do":"run","command":"dir"}""", """{"do":"open","app":"Paint"}""", """{"do":"click_at","x":1,"y":1,"with":"ctrl"}"""])
                Assert.IsFalse(Chinese(HostText.Wording(JsonNode.Parse(act)!.AsObject())), act);
            Assert.AreEqual("Click “Send”", HostText.Wording(JsonNode.Parse("""{"do":"click","target":"Send"}""")!.AsObject()));   // the first steps go by it
        } finally {
            Lang.En = false;
        }
    }

    /// <summary>The model is reminded of the language of the user's last words, unless they tell nothing.</summary>
    [TestMethod] public void WhoeverDoesNotSpeakChineseIsAnsweredSo() {
        foreach (string[] words in (string[][])[["Can you hear me?"], ["打开 Excel", "Close it, please"], ["What is this?", "OK."]]) Assert.AreNotEqual("", Session.Speech(words), string.Join('|', words));
        foreach (string[] words in (string[][])[["能听见吗"], ["Close it, please", "打开 Excel"], ["打开它", "OK."], ["OK."], ["12 + 34"], []]) Assert.AreEqual("", Session.Speech(words), string.Join('|', words));
    }

    [TestMethod, DoNotParallelize] public void AViewIsInEnglishOnAChineseWindows() {
        Lang.En = true;
        try {
            var n = new Node { Element = null!, Parent = null, Depth = 0, Name = "5", Type = "按钮", Control = Controls.Button, Rect = default, HasText = false };
            n.States.Add("焦点");
            Assert.AreEqual("- button \"5\" [focused]", View.Render([n]));
        } finally {
            Lang.En = false;
        }
    }
}
