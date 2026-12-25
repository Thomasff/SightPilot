import { signal } from "@preact/signals";
import { Bell, ChartColumn, FolderCheck, Info, Keyboard, KeyRound, PanelTop, Plus, Shield, X } from "lucide-preact";
import { useEffect, useState } from "preact/hooks";
import { request, send, settings, updates, voiceModel } from "../link";
import { rich, t } from "../text";
import { company, deepSeek, mainInUse } from "./services";
import type { Page } from "../protocol";
import { Button, Progress, Segments } from "../ui";
import { coming, download, hears, noRoom, standing, Where } from "../voice";
import { AboutSection } from "./about";
import { BarSection } from "./bar";
import { HotkeySection } from "./hotkey";
import { KeySection } from "./key";
import { Aside, Group, Row, Toggle } from "./parts";
import { change, notice, save } from "./save";
import "./settings.css";
import { UsageSection } from "./usage";

const SECTIONS = {
  bar: { Icon: PanelTop, Body: BarSection },
  hotkey: { Icon: Keyboard, Body: HotkeySection },
  notify: { Icon: Bell, Body: NotifySection },
  key: { Icon: KeyRound, Body: KeySection },
  usage: { Icon: ChartColumn, Body: UsageSection },
  folders: { Icon: FolderCheck, Body: FoldersSection },
  privacy: { Icon: Shield, Body: PrivacySection },
  about: { Icon: Info, Body: AboutSection },
};
/** Kept while the user looks at another page. */
const open = signal<keyof typeof SECTIONS | null>(null);

/** The manager window's page of settings. */
export function SettingsPage({ page }: { page: Page }) {
  const { hasKey } = settings.value!.model;
  // Without a key nothing else matters yet.
  const at = open.value ?? (hasKey ? "bar" : "key");
  const { Body } = SECTIONS[at];
  useEffect(() => {
    const to = page.tab === "key" ? "key" : page.section;
    if (to) open.value = to;
  }, [page]);
  // Stays put when the first key is saved, and tells nothing old when the page is opened again.
  useEffect(() => {
    open.value ??= at;
    return () => void (notice.value = null);
  }, []);
  return (
    <div class="settings">
      <nav aria-label={t("settings.nav")}>
        {(Object.entries(SECTIONS) as [typeof at, typeof SECTIONS[typeof at]][]).map(([id, s]) => (
          <button key={id} type="button" aria-current={id === at ? "page" : undefined}
            onClick={() => ((open.value = id), (notice.value = null))}>
            <s.Icon size={16} />
            {t(`settings.pages.${id}`)}
            {id === "key" && !hasKey && <span class="tag warn">{t("settings.missing")}</span>}
            {id === "about" && updates.value?.latest && <span class="tag accent">{t("common.newVersion")}</span>}
          </button>
        ))}
      </nav>
      <div class="scroll" key={at}>
        <div class="body">
          {at !== "about" && <h2>{t(`settings.pages.${at}`)}</h2>}
          <Body />
        </div>
      </div>
      <Notice />
    </div>
  );
}

function Notice() {
  const n = notice.value;
  return (
    <div class="notice" role="status">
      {n && (
        <div class={n.bad ? "glass bad" : "glass"}>
          <span>{n.text}</span>
          {n.undo && <Button onClick={() => void save(typeof n.undo === "function" ? n.undo() : n.undo!)}>{t("common.undo")}</Button>}
          <Button look="quiet" icon={<X size={14} />} label={t("common.dismiss")} onClick={() => (notice.value = null)} />
        </div>
      )}
    </div>
  );
}

/** The model that understands speech, and where it is. */
function SpeechRows() {
  const { state, got, total, problem } = voiceModel.value!;
  const [deleting, setDeleting] = useState(false);
  useEffect(() => setDeleting(false), [state]);
  const remove = async () => {
    setDeleting(false);
    try {
      await request("voiceModel.delete", {});
    } catch (e) {
      notice.value = { text: (e as Error).message, bad: true };
    }
  };
  if (deleting) {
    return (
      <Row title={t("voice.model")} about={t("voice.deleting")}>
        <Button onClick={() => setDeleting(false)}>{t("common.keep")}</Button>
        <Button look="danger" onClick={() => void remove()}>{t("common.delete")}</Button>
      </Row>
    );
  }
  const partly = !coming.value && state !== "ready" && got > 0;
  return (
    <>
      <Row title={t("voice.model")} about={<span class={state === "failed" ? "bad" : "standing"} role="status">{standing()}</span>}>
        {(state === "ready" || partly) && <Button look="quiet" onClick={() => setDeleting(true)}>{t("common.delete")}</Button>}
        {state === "downloading" ? <Button onClick={() => send({ type: "voiceModel.cancel" })}>{t("voice.pause")}</Button>
          : state === "missing" || state === "failed" ? (
            <Button look="primary" disabled={noRoom.value} onClick={download}>{t(state === "failed" ? "common.retry" : got > 0 ? "voice.goOn" : "voice.download")}</Button>
          ) : null}
        {(coming.value || partly) && <Progress at={got / total} still={state !== "downloading" || !!problem} />}
      </Row>
      <div class="row placed"><Where /></div>
    </>
  );
}

function NotifySection() {
  const { notify, mic } = settings.value!;
  const listen = (enabled: boolean) => {
    if (!enabled || hears.value) return void save({ mic: { enabled } });
    notice.value = { text: t("voice.first") };
    settings.value = { ...settings.value! };   // the switch goes back
  };
  return (
    <>
      <Group title={t("settings.notify.windows")}>
        <Toggle title={t("settings.notify.done.title")} about={t("settings.notify.done.about")} on={notify.done} onChange={(done) => void save({ notify: { done } })} />
        <Toggle title={t("settings.notify.needed.title")} about={t("settings.notify.needed.about")} on={notify.needed} onChange={(needed) => void save({ notify: { needed } })} />
      </Group>
      <Group title={t("settings.mic.title")}>
        {voiceModel.value && <SpeechRows />}
        <Toggle title={t("settings.mic.always.title")} about={t("settings.mic.always.about")} on={mic.enabled} onChange={listen} />
      </Group>
      <Aside more={<p>{t("settings.mic.more")}</p>}>
        {t("settings.mic.note")}
      </Aside>
    </>
  );
}

function FoldersSection() {
  const { trustedDirs: dirs, commands } = settings.value!;
  const add = () => change(async () => {
    const dir = await request("host.pick-folder", {});
    const now = settings.value!.trustedDirs;
    if (dir && !now.some((d) => d.toLowerCase() === dir.toLowerCase()))
      await request("settings.set", { patch: { trustedDirs: [...now, dir] } });
  });
  return (
    <>
      <p class="lead">{t("settings.folders.lead")}</p>
      <Group>
        {dirs.map((dir) => (
          <Row key={dir} title={<span class="path">{dir}</span>} about={/^[a-z]:\\$/i.test(dir) && <span class="bad">{t("settings.folders.wholeDrive")}</span>}>
            <Button look="quiet" aria-label={t("settings.folders.untrust", { dir })}
              onClick={() => void save({ trustedDirs: dirs.filter((d) => d !== dir) }, { text: t("settings.folders.untrusted", { dir }), undo: () => ({ trustedDirs: [...settings.value!.trustedDirs, dir] }) })}>{t("common.remove")}</Button>
          </Row>
        ))}
        {dirs.length === 0 && <Row title={t("settings.folders.none.title")} about={t("settings.folders.none.about")} />}
      </Group>
      <Button icon={<Plus size={16} />} onClick={() => void add()}>{t("settings.folders.add")}</Button>
      <Aside more={<p>{t("settings.folders.more")}</p>}>{t("settings.folders.note")}</Aside>
      <Group title={t("settings.commands.title")}>
        <Row title={t("settings.commands.when")} about={commands === "auto" ? t("settings.commands.auto.about") : t("settings.commands.ask.about")}>
          <Segments label={t("settings.commands.label")} value={commands} onChange={(commands) => void save({ commands })}
            options={[{ value: "auto", text: t("settings.commands.auto.title") }, { value: "ask", text: t("settings.commands.ask.title") }]} />
        </Row>
      </Group>
      {commands === "auto" && <p class="aside">{t("settings.commands.note")}</p>}
    </>
  );
}

function PrivacySection() {
  const { model } = settings.value!;
  const main = mainInUse(model), { quick } = model;
  const to = company(main?.url ?? deepSeek.url);
  return (
    <>
      <h3>{t("settings.privacy.sent")}</h3>
      <p>{t("settings.privacy.screen", { to })}</p>
      <p>{t("settings.privacy.idle")}</p>
      <p>{t("settings.privacy.files")}</p>
      <p>{t("settings.privacy.listening")}</p>
      <p>{t("settings.privacy.commands")}</p>
      <p>{t("settings.privacy.provider")}</p>
      {quick?.url && <p>{rich("settings.privacy.quick", { to: company(quick.url), url: <span class="path">{quick.url}</span> })}</p>}
      <p>{t("settings.privacy.updates")}</p>
      {voiceModel.value && <p>{t("settings.privacy.voiceModel")}</p>}
      <h3>{t("settings.privacy.kept")}</h3>
      <p>{t("settings.privacy.keptWhat")}</p>
      <p>{t("settings.privacy.steps")}</p>
      <p>{t("settings.privacy.usage")}</p>
      <h3>{t("settings.privacy.notKept")}</h3>
      <p>{t("settings.privacy.screenshots")}</p>
      <h3>{t("settings.privacy.unseen")}</h3>
      <p>{t("settings.privacy.unseenWhat")}</p>
      <h3>{t("settings.privacy.history")}</h3>
      <p>{t("settings.privacy.historyHow")}</p>
    </>
  );
}
