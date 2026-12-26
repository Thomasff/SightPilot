import { useState } from "preact/hooks";
import { holdProblem, hotkeyProblem, settings } from "../link";
import type { HoldKey, Settings } from "../protocol";
import { t } from "../text";
import { Segments } from "../ui";
import { hotkeyText } from "../ui/keys";
import { Aside, Group, Row } from "./parts";
import { save } from "./save";

type Hotkey = Settings["hotkey"];

/** The key's name in the settings, by its place on the keyboard: an input method hides what it would type.
 *  SettingsStore.cs has the same list. */
function nameOf(code: string) {
  const plain = /^(?:Key([A-Z])|Digit([0-9])|(F(?:[1-9]|1[0-9]|2[0-4])|Space|Insert|Home|End|PageUp|PageDown)|Arrow(Up|Down|Left|Right))$/.exec(code);
  return plain?.slice(1).find(Boolean);
}

function warning(h: Hotkey) {
  if (h.kind === "double") {
    if (h.key === "Alt") return t("hotkey.warn.alt");
    if (h.key === "Shift") return t("hotkey.warn.shift");
    return null;
  }
  if (h.keys === "Ctrl+Space") return t("hotkey.warn.ctrlSpace");
  if (h.keys === "Alt+Space") return t("hotkey.warn.altSpace");
  if (/^Ctrl\+[A-Z0-9]$/.test(h.keys)) return t("hotkey.warn.common");
  return null;
}

/** `taken` is a combination that already does something else. */
export function Recorder({ keys, taken, onDone }: { keys: string | null; taken: string | null; onDone: (keys: string) => void }) {
  const [held, setHeld] = useState<string | null>(null);   // null while not recording
  const [problem, setProblem] = useState("");
  const stop = () => (setHeld(null), setProblem(""));

  function press(e: KeyboardEvent) {
    // Tab still leaves, so the keyboard cannot get stuck here.
    if (held === null || e.key === "Tab") return;
    e.preventDefault();
    if (e.key === "Escape") return stop();
    const mods = [e.ctrlKey && "Ctrl", e.altKey && "Alt", e.shiftKey && "Shift"].filter(Boolean).join("+");
    setHeld(mods);
    setProblem("");
    if (["Control", "Alt", "Shift", "Meta"].includes(e.key)) return;
    const key = nameOf(e.code);
    const all = `${mods}+${key}`;
    if (e.metaKey) setProblem(t("hotkey.no.win"));
    else if (!key) setProblem(t("hotkey.no.key"));
    else if (!e.ctrlKey && !e.altKey) setProblem(t("hotkey.no.alone"));
    else if (all === taken) setProblem(t("hotkey.no.taken"));
    else if (all === "Alt+F4") setProblem(t("hotkey.no.close"));
    else {
      stop();
      onDone(all);
    }
  }

  return (
    <div class="recorder">
      <button type="button" class={`field ${held === null ? "" : "recording"}`} aria-label={t("hotkey.recorder", { keys: keys ? hotkeyText({ kind: "combo", keys }) : t("hotkey.unset") })}
        onClick={() => setHeld("")} onBlur={stop} onKeyDown={press}
        onKeyUp={(e) => held !== null && (e.preventDefault(), setHeld([e.ctrlKey && "Ctrl", e.altKey && "Alt", e.shiftKey && "Shift"].filter(Boolean).join("+")))}>
        {held === null ? (keys ? hotkeyText({ kind: "combo", keys }) : t("hotkey.record")) : held ? `${held.replaceAll("+", " + ")} + …` : t("hotkey.press")}
      </button>
      <span role="status" class={problem ? "bad" : "faint"}>{problem || (held === null ? "" : t("hotkey.esc"))}</span>
    </div>
  );
}

function HoldGroup() {
  const { hotkey, mic: { hold } } = settings.value!;
  const [kind, setKind] = useState(hold.kind);
  const change = (to: HoldKey) => void save({ mic: { hold: to } });
  return (
    <>
      <Group title={t("hotkey.hold.title")}>
        <Row title={t("hotkey.hold.which")} about={t("hotkey.hold.about")}>
          <Segments label={t("hotkey.hold.label")} value={kind}
            options={[{ value: "key", text: t("keys.rightCtrl") }, { value: "combo", text: t("hotkey.combo") }, { value: "off", text: t("hotkey.hold.off") }]}
            onChange={(v) => {
              setKind(v);
              // Choosing "combo" changes nothing until one was recorded.
              if (v !== "combo") change({ kind: v });
            }} />
        </Row>
        {kind === "combo" && (
          <Row title={t("hotkey.combo")} about={t("hotkey.mustHave")}>
            <Recorder keys={hold.kind === "combo" ? hold.keys : null} taken={hotkey.kind === "combo" ? hotkey.keys : null}
              onDone={(keys) => change({ kind: "combo", keys })} />
          </Row>
        )}
      </Group>
      {holdProblem.value && <p class="warn" role="alert">{holdProblem.value}</p>}
      {hold.kind === "key" ? (
        <Aside more={<p>{t("hotkey.hold.more")}</p>}>{t("hotkey.hold.after")}{hotkey.kind === "double" && <><br />{t("hotkey.hold.second", { key: hotkey.key })}</>}</Aside>
      ) : <p class="aside">{t("hotkey.hold.onBar")}</p>}
    </>
  );
}

export function HotkeySection() {
  const { hotkey, mic: { hold } } = settings.value!;
  // Choosing "combo" changes nothing until one was recorded.
  const [combo, setCombo] = useState(hotkey.kind === "combo");
  const warn = combo === (hotkey.kind === "combo") ? warning(hotkey) : null;
  return (
    <>
      <p class="lead">{t("hotkey.lead")}</p>
      <Group>
        <Row title={t("hotkey.now")}><strong>{hotkeyText(hotkey)}</strong></Row>
        <Row title={t("hotkey.how")}>
          <Segments label={t("hotkey.howLabel")} value={combo ? "combo" : "double"}
            options={[{ value: "double", text: t("hotkey.double") }, { value: "combo", text: t("hotkey.combo") }]}
            onChange={(v) => {
              setCombo(v === "combo");
              if (v === "double" && hotkey.kind === "combo") void save({ hotkey: { kind: "double", key: "Ctrl" } });
            }} />
        </Row>
        {combo ? (
          <Row title={t("hotkey.combo")} about={t("hotkey.comboAbout")}>
            <Recorder keys={hotkey.kind === "combo" ? hotkey.keys : null} taken={hold.kind === "combo" ? hold.keys : null} onDone={(keys) => void save({ hotkey: { kind: "combo", keys } })} />
          </Row>
        ) : (
          <Row title={t("hotkey.doubleWhich")} about={t("hotkey.doubleAbout")}>
            <Segments label={t("hotkey.doubleWhich")} value={hotkey.kind === "double" ? hotkey.key : "Ctrl"}
              options={(["Ctrl", "Alt", "Shift"] as const).map((k) => ({ value: k, text: k }))}
              onChange={(key) => void save({ hotkey: { kind: "double", key } })} />
          </Row>
        )}
      </Group>
      {hotkeyProblem.value && <p class="warn" role="alert">{hotkeyProblem.value}</p>}
      {warn && <p class="warn">{warn}</p>}
      <HoldGroup />
      <p class="aside">{t("hotkey.stop")}</p>
      <Aside more={<p>{t("hotkey.dead")}</p>}>{t("hotkey.deadTitle")}</Aside>
    </>
  );
}
