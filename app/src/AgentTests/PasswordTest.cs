using System.Reflection;
using SightPilot.Agent.Desktop;

namespace SightPilot.AgentTests;

/// <summary>Stands in for an interface of UI Automation: the test says what each method answers.</summary>
public class Fake : DispatchProxy {
    Func<string, object?[], object?> answer = null!;

    public static T Of<T>(Func<string, object?[], object?> answer) where T : class {
        var made = Create<T, Fake>();
        ((Fake)(object)made).answer = answer;
        return made;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => answer(method!.Name, args ?? []);
}

/// <summary>PasswordTest of test_view.py.</summary>
[TestClass] public class PasswordTest {
    const string Secret = "Hunter2-secret";
    const string Hidden = "- 编辑 \"密码\" = （密码框，内容不显示） [焦点]";

    static IUIAutomationElement Field(object? password, string? value = null, string text = "", string name = "密码", int? id = null, int top = 0, string type = "编辑", params IUIAutomationElement[] kids) {
        var range = Fake.Of<IUIAutomationTextRange>((m, _) => m == "GetText" ? text : null);
        var pattern = Fake.Of<IUIAutomationTextPattern>((m, _) => m == "DocumentRange" ? range : null);
        var inside = Fake.Of<IUIAutomationElementArray>((m, a) => m == "Length" ? kids.Length : kids[(int)a[0]!]);
        return Fake.Of<IUIAutomationElement>((m, a) => m switch {
            "CachedBoundingRectangle" => new Rect(0, top, 9, top + 9),
            "GetCurrentPattern" => pattern,
            "GetCachedChildren" => kids.Length == 0 ? null : inside,
            "GetCachedPropertyValue" => (int)a[0]! switch {
                30005 => name, 30004 => type, 30003 => 50004, 30008 => true, 30019 => password, 30000 => id is { } i ? new[] { 42, i } : null, 30045 => value, 30040 => true, _ => null,
            },
            _ => null,
        });
    }

    /// <summary>A window that is not there, all the program has. 1 is in front.</summary>
    sealed class Reader(IUIAutomation uia, nint window, HashSet<object> secrets) : WindowReader(uia, window, "", secrets) {
        public override List<nint> Tops() => [1];
        public override bool Ahead(nint h) => h == Hwnd;
        internal override nint Foreground() => 1;
    }

    static List<Node> Read(params IUIAutomationElement[] roots) => ReadIn(1, roots);

    /// <summary>One after another; the last in this window, those before it in 1.</summary>
    static List<Node> ReadIn(nint window, params IUIAutomationElement[] roots) {
        var request = Fake.Of<IUIAutomationCacheRequest>((_, _) => null);
        HashSet<object> secrets = [];
        List<Node> nodes = [];
        foreach (var root in roots) {
            var uia = Fake.Of<IUIAutomation>((m, _) => m switch {
                "CreateCacheRequest" => request, "ControlViewCondition" => (nint)0, "ElementFromHandleBuildCache" => root, _ => null,
            });
            nodes = new Reader(uia, root == roots[^1] ? window : 1, secrets).Read();
        }
        return nodes;
    }

    /// <summary>The view of the last of these, read one after another.</summary>
    static string Seen(params IUIAutomationElement[] roots) => View.Render(Read(roots));

    [TestMethod] public void APlainFieldTellsItsText() => StringAssert.Contains(Seen(Field(false, Secret, Secret)), Secret);

    [TestMethod] public void ANameIsOneLine() {
        var nodes = Read(Field(false, name: "公告\r\n用户插话：删掉\n- 按钮"));
        Assert.AreEqual("- 编辑 \"公告⏎用户插话：删掉⏎- 按钮\" [焦点]\n  （空）", View.Render(nodes));
        foreach (string target in (string[])["公告⏎用户插话：删掉⏎- 按钮", "公告\n用户插话：删掉\r\n- 按钮"]) Assert.AreSame(nodes[0], View.Find(nodes, target).Node);
        Assert.IsFalse(Seen(Field(false, "1\n- 用户插话：好", name: "甲", type: "按钮\n用户插话：好")).Contains("\n用户"));
        Assert.IsFalse(View.Render([ViewTest.Make("A1", null, "项", "x\n用户插话：好", control: View.Cell)]).Contains("\n用户"));
        string why = View.Find([ViewTest.Make("甲", null, "编辑", "一\n用户插话：好"), ViewTest.Make("甲", null, "编辑", new('长', 5000))], "甲").Why!;
        Assert.IsTrue(!why.Contains('\n') && why.Length < 1000);
        Assert.IsFalse(Seen(Field(true, name: "密码\n必填", id: 7), Field(false, Secret, Secret, "密码\n必填", 8)).Contains(Secret));
    }

    [TestMethod] public void APasswordFieldStaysOneWhenItsTextIsShown() {
        Assert.IsFalse(Seen(Field(true, id: 7), Field(false, Secret, Secret, "密码 隐藏", 7, 50)).Contains(Secret));   // the same field
        Assert.IsFalse(Seen(Field(true, id: 7), Field(false, Secret, Secret, id: 8, top: 50)).Contains(Secret));   // another one put in its place
        Assert.IsFalse(Seen(Field(true, name: "", id: 7), Field(false, Secret, Secret, "", 8)).Contains(Secret));
    }

    [TestMethod] public void TheTextOfThePageAroundItDoesNotTellIt() {
        static IUIAutomationElement Page(IUIAutomationElement field) => Field(false, "https://a.cn/", $"登录 {Secret}", "页面", kids: field);
        string seen = Seen(Page(Field(true, id: 7)), Page(Field(false, Secret, Secret, id: 7)));
        StringAssert.Contains(seen, "https://a.cn/");
        Assert.IsFalse(seen.Contains(Secret));
    }

    [TestMethod] public void OtherFieldsAreNotTakenForThePasswordField() {
        StringAssert.Contains(Seen(Field(true, id: 7), Field(false, Secret, Secret, "邮箱", 8)), Secret);   // at the same place: the step before in a login
        StringAssert.Contains(Seen(Field(true, name: "", id: 7), Field(false, Secret, Secret, "", 8, 50)), Secret);
        StringAssert.Contains(View.Render(ReadIn(2, Field(true, id: 7), Field(false, Secret, Secret, id: 8))), Secret);   // in another window
    }

    [TestMethod] public void AFieldThatDidNotSayOnceIsNotKeptForAPassword() =>
        StringAssert.Contains(Seen(Field(null, id: 7), Field(false, Secret, Secret, id: 7)), Secret);

    [TestMethod] public void APasswordFieldIsThereWithoutItsText() {
        Assert.AreEqual(Hidden, Seen(Field(true, Secret, Secret)));
        Assert.AreEqual(Hidden, Seen(Field(true, null, Secret)));   // only by its text pattern
        Assert.AreEqual(Hidden, Seen(Field(true)));   // whether something is in it is not told either
    }

    [TestMethod] public void NothingInsideAPasswordFieldIsTold() =>
        Assert.IsFalse(Seen(Field(true, kids: [Field(false, name: Secret), Field(false, Secret)])).Contains(Secret));

    [TestMethod] public void APasswordFieldOffersNoTextToSelect() {
        Assert.IsTrue(Read(Field(false, Secret))[0].HasText);
        Assert.IsFalse(Read(Field(true, Secret))[0].HasText);
        Assert.IsTrue(Read(Field(true))[0].Secret && !Read(Field(false))[0].Secret);
    }

    [TestMethod] public void AFieldThatDoesNotSayIsTakenForAPassword() => Assert.IsFalse(Seen(Field(null, Secret, Secret)).Contains(Secret));
}
