import { HardDrive, MonitorOff, MonitorUp } from "lucide-preact";
import type { ComponentChildren } from "preact";
import { useEffect, useRef, useState } from "preact/hooks";
import { request, settings } from "../link";
import { GetKey, KeyInput, sendKey } from "../settings/key";
import { deepSeek, isOf, mainInUse, type Tested, verdict } from "../settings/services";
import { Button } from "../ui";
import { press } from "../ui/keys";
import { Ball } from "./Ball";
import { Hello, Skip } from "./parts";
import { TryIt } from "./TryIt";
import "./welcome.css";

/** Shown instead of the manager's pages until it is finished once, and then for the user's first call. Everything takes
 *  place below one ball of light, which stays while the words change. */
export function First() {
  const { welcomed } = settings.value!;
  const met = useRef(!welcomed);   // it has said hello already when the user gets to their first call
  return (
    <main class="stage">
      <Ball />
      {welcomed ? <TryIt greet={!met.current} /> : <Welcome />}
    </main>
  );
}

function Welcome() {
  const { hotkey, model } = settings.value!;
  const [at, setAt] = useState<"hello" | "cloud" | "key">("hello");
  const box = useRef<HTMLInputElement>(null);
  const [typed, setTyped] = useState(false);   // whether there is anything in the box, never what
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const saved = mainInUse(model);
  const [service, setService] = useState(saved && !isOf(deepSeek, saved) ? { name: saved.name, url: saved.url } : null);   // null: the recommended one
  const [warned, setWarned] = useState(false);   // it works, but not well, and the user knows
  useEffect(() => {
    if (at === "key") box.current!.focus();
  }, [at]);

  /** @param test the key has to work, as the first steps come next */
  async function finish(test: boolean) {
    if (busy) return;
    setBusy(true);
    setProblem("");
    try {
      if (test) {
        if (box.current?.value) await sendKey(box.current, model.key, service ?? deepSeek);
        else if (service && saved && (service.name !== saved.name || service.url !== saved.url)) await request("settings.key", { id: saved.id, ...service });
        if (!warned) {
          const { bad, text } = verdict(await request<Tested>("settings.test", { quick: false }));
          if (bad) {
            setWarned(true);
            throw new Error(text);
          }
        }
      }
      await request("settings.set", { patch: { welcomed: true, tour: test ? "try" : "off" } });
    } catch (e) {
      setProblem((e as Error).message);
      setBusy(false);
      setAt("key");
    }
  }

  if (at === "hello") {
    return (
      <>
        <Hello />
        <div class="words greeted" key="hello">
          <h1>我是 SightPilot</h1>
          <p class="sub">告诉我要做什么，我看着屏幕替你操作。</p>
          <Button look="primary" class="next" onClick={() => setAt("cloud")}>继续</Button>
        </div>
      </>
    );
  }
  if (at === "cloud") {
    return (
      <div class="words many" key="cloud">
        <h1>屏幕和你说的话会发到云端</h1>
        <ul>
          <Point icon={<MonitorUp size={26} />} title="做任务时会发送">
            屏幕截图、窗口里的文字和你说的话会发给你选的云端模型，用来判断该怎么操作。不想发送的内容，请先关掉或最小化。
          </Point>
          <Point icon={<MonitorOff size={26} />} title="没有任务时不截图">后台没有工作、也没有打开“一直听”时，什么都不发送。</Point>
          <Point icon={<HardDrive size={26} />} title="记录只存在这台电脑上">截图不保存，对话文字可以随时删除。</Point>
        </ul>
        <Button look="primary" class="next" disabled={busy} onClick={() => (model.hasKey ? void finish(true) : setAt("key"))}>
          {busy ? "正在测试密钥…" : "继续"}
        </Button>
      </div>
    );
  }
  const ready = model.hasKey || typed;
  return (
    <>
      <div class="words" key="key">
        <h1>填写模型密钥</h1>
        <p class="sub">{service ? "要兼容 OpenAI 格式，还要能看图。没有测过的可能点不准。" : "推荐用 DeepSeek，看图和操作电脑都用它测过。费用由它向你收取。"}<br />密钥加密后只存在这台电脑上。</p>
        <div class="key" onInput={() => (setTyped(!!box.current!.value.trim()), setWarned(false), setProblem(""))}>
          {service && (
            <>
              <input class="field" aria-label="接口地址" placeholder="接口地址，https://…/v1" value={service.url} spellcheck={false}
                onInput={(e) => setService({ ...service, url: e.currentTarget.value })} />
              <input class="field" aria-label="模型名称" placeholder="模型名称" value={service.name} spellcheck={false}
                onInput={(e) => setService({ ...service, name: e.currentTarget.value })} />
            </>
          )}
          <KeyInput box={box} onEnter={() => ready && void finish(true)} />
          <p role="status" class={problem ? "bad" : ""}>
            {problem || (busy ? "正在测试密钥…" : ready ? "" : `没有密钥不能开始任务。以后也可以在设置里填，填好后${press(hotkey)} 叫我。`)}
          </p>
          <div class="ways">
            {!service && <GetKey of={deepSeek} say={(text) => setProblem(text ?? "")} />}
            <Button look="quiet" disabled={busy} onClick={() => (setService(service ? null : { name: "", url: "" }), setProblem(""), setWarned(false))}>
              {service ? "改用推荐的 DeepSeek" : "用其他模型"}
            </Button>
          </div>
        </div>
        <Button look="primary" class="next" disabled={busy || !ready} onClick={() => void finish(true)}>{warned ? "仍然使用" : problem ? "重试" : "开始使用"}</Button>
      </div>
      <Skip key="skip" disabled={busy} onClick={() => void finish(false)} />
    </>
  );
}

function Point(p: { icon: ComponentChildren; title: string; children: ComponentChildren }) {
  return <li>{p.icon}<div><h2>{p.title}</h2><p>{p.children}</p></div></li>;
}
