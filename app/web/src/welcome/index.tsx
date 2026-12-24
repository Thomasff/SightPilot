import { Keyboard, KeyRound, Mic, MonitorUp } from "lucide-preact";
import type { ComponentChildren } from "preact";
import { useRef, useState } from "preact/hooks";
import { request, settings } from "../link";
import { KeyInput, sendKey } from "../settings/key";
import { Button, Switch } from "../ui";
import { holdText, hotkeyText } from "../ui/keys";
import "../settings/settings.css";
import "./welcome.css";

/** Shown instead of the manager's pages until it is finished once. */
export function Welcome() {
  const { hotkey, mic, model } = settings.value!;
  const box = useRef<HTMLInputElement>(null);
  const [typed, setTyped] = useState(false);   // whether there is anything in the box, never what
  const [listen, setListen] = useState(mic.enabled);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const [bad, setBad] = useState(false);   // the key was saved, and does not work
  const hold = holdText(mic.hold);
  const asks = !model.hasKey || bad;

  /** @param test the key has to work, as the first steps come next */
  async function finish(test: boolean) {
    if (busy) return;
    setBusy(true);
    setProblem("");
    try {
      if (box.current?.value) await sendKey(box.current, model.key);
      if (test) {
        setBad(true);
        await request("settings.test", { quick: false });
      }
      await request("settings.set", { patch: { mic: { enabled: listen }, welcomed: true, tour: test ? "try" : "off" } });
    } catch (e) {
      setProblem((e as Error).message);
      setBusy(false);
    }
  }

  return (
    <main class="settings welcome">
      <div class="scroll">
        <div class="body">
          <h1>开始使用 SightPilot</h1>
          <p class="lead">你说要做什么，它看着屏幕替你操作。你可以随时插话、接手或让它停下。</p>

          <section class="cloud" aria-labelledby="cloud">
            <MonitorUp size={20} aria-hidden="true" />
            <div>
              <h2 id="cloud">屏幕内容和你说的话会发到云端</h2>
              <p>做任务时，它会把屏幕截图、窗口里的文字和你说的话发给云端模型（DeepSeek），才知道该怎么操作。屏幕上有不想发出去的内容，请先关掉或最小化。</p>
              <p>没有任务时不会截图，后台也没有工作时，不打开下面的“一直听”就什么都不发送。截图不保存，对话文字只存在这台电脑上，可以随时删除。</p>
            </div>
          </section>

          <div class="rows">
            <Part icon={<KeyRound size={20} />} title="模型密钥"
              about={!asks ? "已经保存过，不用再填。" : "填你自己的 DeepSeek API 密钥，费用由 DeepSeek 向你收取。密钥加密后只存在这台电脑上。"}>
              {asks && (
                <div onInput={() => setTyped(!!box.current!.value.trim())}>
                  <KeyInput box={box} onEnter={() => void finish(true)} />
                </div>
              )}
            </Part>
            <Part icon={<Mic size={20} />} title="一直听" about={`打开后不用按键就能说话，没有任务时也听。听到的话在本机转成文字，再发到云端判断是不是在叫它，旁人说的也可能包含在内。不打开也能说：按住${hold ? `${hold} ` : "状态条上的麦克风"}说，松开后变成文字，看过再发。`}
              side={<Switch on={listen} label="一直听" onChange={setListen} />} />
            <Part icon={<Keyboard size={20} />} title={<>要用时，<strong>{hotkeyText(hotkey)}</strong></>}
              about="在任何软件里按，状态条就会出现，输入要做的事再按回车。再按一次就收起。这个快捷键可以在设置里改。" />
          </div>
        </div>
      </div>
      <footer>
        <div>
          <p role="status" class={problem ? "bad" : ""}>
            {problem || (busy ? "正在测试密钥能不能用…" : model.hasKey ? "" : typed ? "会先测试一下密钥能不能用。" : "没有密钥不能开始任务。可以先进去看看，以后在设置里填。")}
          </p>
          {bad && problem && <Button onClick={() => void finish(false)}>先进去看看</Button>}
          <Button look={model.hasKey || typed ? "primary" : undefined} disabled={busy} onClick={() => void finish(model.hasKey || typed)}>
            {bad && problem ? "再试一次" : model.hasKey || typed ? "开始使用" : "先不填，进去看看"}
          </Button>
        </div>
      </footer>
    </main>
  );
}

function Part(p: { icon: ComponentChildren; title: ComponentChildren; about: string; side?: ComponentChildren; children?: ComponentChildren }) {
  return (
    <section class="row part">
      {p.icon}
      <div class="what">{p.title}<small>{p.about}</small>{p.children}</div>
      {p.side}
    </section>
  );
}
