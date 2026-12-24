using System.Reflection;
using System.Runtime.InteropServices;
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

    static IUIAutomationElement Field(object? password, string? value = null, string text = "", string name = "密码", int? id = null, int top = 0, params IUIAutomationElement[] kids) {
        var range = Fake.Of<IUIAutomationTextRange>((m, _) => m == "GetText" ? text : null);
        var pattern = Fake.Of<IUIAutomationTextPattern>((m, _) => m == "DocumentRange" ? range : null);
        var inside = Fake.Of<IUIAutomationElementArray>((m, a) => m == "Length" ? kids.Length : kids[(int)a[0]!]);
        return Fake.Of<IUIAutomationElement>((m, a) => m switch {
            "CachedBoundingRectangle" => new Rect(0, top, 9, top + 9),
            "GetCurrentPattern" => pattern,
            "GetCachedChildren" => kids.Length == 0 ? null : inside,
            "GetCachedPropertyValue" => (int)a[0]! switch {
                30005 => name, 30004 => "编辑", 30003 => 50004, 30008 => true, 30019 => password, 30000 => id is { } i ? new[] { 42, i } : null, 30045 => value, 30040 => true, _ => null,
            },
            _ => null,
        });
    }

    /// <summary>The window in front stands for the one read: only there does a field have the focus.</summary>
    static List<Node> Read(params IUIAutomationElement[] roots) {
        var request = Fake.Of<IUIAutomationCacheRequest>((_, _) => null);
        bool given = false;   // the other windows of that program show nothing
        var root = roots[0];
        var uia = Fake.Of<IUIAutomation2>((m, _) => {
            if (m == "CreateCacheRequest") return request;
            if (m == "ControlViewCondition") return (nint)0;
            if (m != "ElementFromHandleBuildCache") return null;
            if (given) throw new COMException();
            given = true;
            return root;
        });
        for (int i = 0; i < 20; i++) {
            nint front = GetForegroundWindow();
            var reader = new WindowReader(uia, front, "");
            List<Node> nodes = [];
            foreach (var each in roots) {
                (root, given) = (each, false);
                nodes = reader.Read();
            }
            if (front != 0 && nodes[0].States.Contains("焦点")) return nodes;
            Thread.Sleep(50);   // another window came to the front meanwhile
        }
        throw new AssertInconclusiveException("no window stays in front");
    }

    /// <summary>The view of the last of these, read one after another.</summary>
    static string Seen(params IUIAutomationElement[] roots) => View.Render(Read(roots));

    [TestMethod] public void APlainFieldTellsItsText() => StringAssert.Contains(Seen(Field(false, Secret, Secret)), Secret);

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

    [DllImport("user32")] static extern nint GetForegroundWindow();
}
