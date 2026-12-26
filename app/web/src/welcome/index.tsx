import { HardDrive, MonitorOff, MonitorUp } from "lucide-preact";
import type { ComponentChildren } from "preact";
import { useEffect, useRef, useState } from "preact/hooks";
import { request, settings, voiceModel } from "../link";
import { GetKey, KeyInput, sendKey } from "../settings/key";
import { deepSeek, isOf, mainInUse, remarks, type Tested, verdict } from "../settings/services";
import { t } from "../text";
import { Button } from "../ui";
import { bytes } from "../text/format";
import { press } from "../ui/keys";
import { coming, download, hears, noRoom, standing, Where } from "../voice";
import { Ball } from "./Ball";
import { Hello, Skip } from "./parts";
import { TryIt } from "./TryIt";
import "./welcome.css";

/** Shown instead of the manager's pages until it is finished once, and then for the user's first call. Everything takes
 *  place below one ball of light, which stays while the words change.
 *  @param back the user was here before and only looked at the settings */
export function First({ back }: { back: boolean }) {
  const { welcomed } = settings.value!;
  const met = useRef(!welcomed || back);   // it has said hello already when the user gets to their first call
  return (
    <main class="stage">
      <Ball />
      {welcomed ? <TryIt greet={!met.current} /> : <Welcome />}
    </main>
  );
}

function Welcome() {
  const { hotkey, model } = settings.value!;
  const [at, setAt] = useState<"hello" | "cloud" | "voice" | "key">("hello");
  const box = useRef<HTMLInputElement>(null);
  const [typed, setTyped] = useState(false);   // whether there is anything in the box, never what
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const saved = mainInUse(model);
  const [ours, setOurs] = useState(!saved || isOf(deepSeek, saved));   // the recommended one
  const [other, setOther] = useState(ours || !saved ? { name: "", url: "" } : { name: saved.name, url: saved.url });
  const service = ours ? deepSeek : other;
  const moved = !!saved && service.url.trim().replace(/\/+$/, "") !== saved.url;   // the key there is was not meant for it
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
        if (box.current?.value) await sendKey(box.current, model.key, service);
        else if (saved && (service.name !== saved.name || service.url !== saved.url)) await request("settings.key", { id: saved.id, ...service });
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

  const toKey = () => (model.hasKey ? void finish(true) : setAt("key"));

  if (at === "hello") {
    return (
      <>
        <Hello />
        <div class="words greeted" key="hello">
          <h1>{t("welcome.hello.title")}</h1>
          <p class="sub">{t("welcome.hello.about")}</p>
          <Button look="primary" class="next" onClick={() => setAt("cloud")}>{t("common.continue")}</Button>
        </div>
      </>
    );
  }
  if (at === "cloud") {
    return (
      <div class="words many" key="cloud">
        <h1>{t("welcome.cloud.title")}</h1>
        <ul>
          <Point icon={<MonitorUp size={26} />} title={t("welcome.cloud.task")}>
            {t("welcome.cloud.taskAbout")}
          </Point>
          <Point icon={<MonitorOff size={26} />} title={t("welcome.cloud.idle")}>{t("welcome.cloud.idleAbout")}</Point>
          <Point icon={<HardDrive size={26} />} title={t("welcome.cloud.local")}>{t("welcome.cloud.localAbout")}</Point>
        </ul>
        <Button look="primary" class="next" disabled={busy} onClick={() => (hears.value || coming.value ? toKey() : setAt("voice"))}>
          {busy ? t("welcome.key.testing") : t("common.continue")}
        </Button>
      </div>
    );
  }
  if (at === "voice") {
    return (
      <div class="words voice" key="voice">
        <h1>{t("welcome.voice.title")}</h1>
        <p class="sub">{hears.value || coming.value ? standing() : t("welcome.voice.about", { size: bytes(voiceModel.value!.total) })}<br />{t("welcome.voice.local")}</p>
        <Where />
        <div class="choices">
          {/* It may turn out to be in the folder chosen. */}
          <Button look="primary" disabled={busy || noRoom.value || voiceModel.value!.state === "moving"} onClick={() => (hears.value || download(), toKey())}>
            {t(busy ? "welcome.key.testing" : hears.value ? "common.continue" : "welcome.voice.yes")}
          </Button>
          {!hears.value && <Button look="quiet" disabled={busy} onClick={toKey}>{t("welcome.voice.no")}</Button>}
        </div>
        {!hears.value && <p class="note">{t("welcome.voice.later")}</p>}
      </div>
    );
  }
  const ready = model.hasKey && !moved || typed;
  function swap() {
    box.current!.value = "";   // a key for one is not to go to the other
    setTyped(false);
    setOurs(!ours);
    setProblem("");
    setWarned(false);
  }
  return (
    <>
      <div class="words" key="key">
        <h1>{ours ? t("welcome.key.title") : t("welcome.key.titleOther")}</h1>
        <p class="sub">{ours ? t("welcome.key.ours") : t("welcome.key.other")}<br />{t("key.safe")}</p>
        <div class="key" onInput={() => (setTyped(!!box.current!.value.trim()), setWarned(false), setProblem(""))}>
          {!ours && (
            <>
              <input class="field" aria-label={t("key.url")} placeholder={t("welcome.key.urlHint")} value={service.url} spellcheck={false}
                onInput={(e) => setOther({ ...other, url: e.currentTarget.value })} />
              <input class="field" aria-label={t("key.model")} placeholder={t("key.model")} value={service.name} spellcheck={false}
                onInput={(e) => setOther({ ...other, name: e.currentTarget.value })} />
            </>
          )}
          <KeyInput box={box} onEnter={() => ready && void finish(true)} hint={ours ? t("key.hint.deepSeek") : t("key.hint.other")} />
          <p role="status" class={problem ? "bad" : ""}>
            {problem || (busy ? t("welcome.key.testing") : ours ? t("welcome.key.only") : remarks(service.url.trim()) || (ready ? "" : t("welcome.key.needed", { press: press(hotkey) })))}
          </p>
          <div class="ways">
            {ours && <GetKey of={deepSeek} say={(text) => setProblem(text ?? "")} />}
            <Button look="quiet" disabled={busy} onClick={swap}>
              {ours ? t("welcome.key.useOther") : t("welcome.key.useOurs")}
            </Button>
          </div>
        </div>
        <Button look="primary" class="next" disabled={busy || !ready} onClick={() => void finish(true)}>{warned ? t("welcome.key.anyway") : problem ? t("common.retry") : t("welcome.start")}</Button>
      </div>
      <Skip key="skip" disabled={busy} onClick={() => void finish(false)} />
    </>
  );
}

function Point(p: { icon: ComponentChildren; title: string; children: ComponentChildren }) {
  return <li>{p.icon}<div><h2>{p.title}</h2><p>{p.children}</p></div></li>;
}
