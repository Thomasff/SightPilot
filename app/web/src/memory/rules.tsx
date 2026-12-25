import { signal, useSignal } from "@preact/signals";
import { ChevronRight, Keyboard, Pencil, Plus, Trash2, X } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { t } from "../text";
import { Button, Fold, Segments, Switch } from "../ui";
import { ChangeRow } from "./changes";
import { change, changes, data, type Draft, drafts, draftsOn, notice, type PageData, type Rule, type RuleForm, select, setDraft } from "./data";
import { Empty, onSave, refocus, Row, Section, Sure } from "./parts";
import { sayKey, sayWhen } from "./say";

type RuleDraft = Extract<Draft, { kind: "rule" }>;

const opened = signal<ReadonlySet<string>>(new Set());

const formOf = (r: Rule): RuleForm => ({ what: r.what, names: r.names ?? [], keys: r.keys ?? [], app: r.app, then: r.then });
const same = (r: Rule) => JSON.stringify(formOf(r));

// ---------- the list ----------

export function Rules({ data: d }: { data: PageData }) {
  const more = useSignal(false);
  const app = d.page.startsWith("app:");
  const all = d.rules ?? [];
  const wanted = changes.value.filter((c) => c.kind === "rule" && (c.page === d.page || (app && c.page === "prefs")));
  const changeOf = (r: Rule) => wanted.find((c) => c.key === r.key);
  // A change to one that holds everywhere is shown here too: it may have been asked for from this page.
  const shown = app ? all.filter((r) => !r.everywhere || changeOf(r)) : all;
  const others = app ? all.filter((r) => r.everywhere && !changeOf(r)) : [];
  const added = wanted.filter((c) => !c.key);
  const fresh = `rule:new:${d.page}`;
  const mine = draftsOn(d.page).filter((x): x is [string, RuleDraft] => x[1].kind === "rule")
    .map(([key, draft]) => ({ key, draft, rule: draft.was === undefined ? undefined : shown.find((r) => r.id === undefined && same(r) === draft.was) }));
  const add = () => setDraft(fresh, { page: d.page, kind: "rule", form: { what: "", names: [], keys: [], app: d.title, then: "ask" } });
  const loose = mine.filter((x) => !x.rule);
  return (
    <Section title={t("rules.title")} about={app ? undefined : t("rules.about")} action={!d.rulesBad && (
      <Button look="quiet" icon={<Plus size={14} />} disabled={!!drafts.value[fresh]} onClick={add}>{t("rules.add")}</Button>
    )}>
      {d.rulesBad ? <div class="m-hint bad"><span>{t("rules.bad", { why: d.rulesBad })}</span></div> : (
        <>
          {shown.length + loose.length + added.length > 0 ? (
            <ul class="m-list">
              {loose.map((x) => <li key={x.key} class="m-row open"><RuleEditor name={x.key} draft={x.draft} data={d} /></li>)}
              {added.map((c) => <ChangeRow key={c.ref} change={c} away={c.page !== d.page} />)}
              {shown.map((r) => {
                const at = mine.find((x) => x.rule === r);
                const c = changeOf(r);
                return [
                  at && <li key={at.key} class="m-row open"><RuleEditor name={at.key} draft={at.draft} data={d} rule={r} /></li>,
                  c ? <ChangeRow key={c.ref} change={c} away={c.page !== d.page} /> : !at && <RuleRow key={r.id ?? `${r.index}:${same(r)}`} rule={r} data={d} />,
                ];
              })}
            </ul>
          ) : <Empty>{t("rules.empty", { app: d.name })}</Empty>}
          {others.length > 0 && (
            <div class="m-others">
              <button type="button" class="m-fold" aria-expanded={more.value} onClick={() => (more.value = !more.value)}>
                <ChevronRight size={14} class="m-chevron" aria-hidden="true" />
                {t("rules.others", { count: others.filter((r) => r.on).length })}
              </button>
              <Fold open={more.value}>
                <ul>{others.map((r) => <li key={r.id ?? r.index} class={r.on ? "" : "dim"}>{r.what}{!r.on && t("rules.isOff")}</li>)}</ul>
                <Button onClick={() => select("prefs")}>{t("rules.toPrefs")}</Button>
              </Fold>
            </div>
          )}
        </>
      )}
    </Section>
  );
}

function RuleRow({ rule: r, data: d }: { rule: Rule; data: PageData }) {
  const key = r.id ?? `${d.page}:${same(r)}`;
  const open = opened.value.has(key);
  const sure = useSignal(false);
  const toggle = () => {
    const next = new Set(opened.value);
    if (!next.delete(key)) next.add(key);
    opened.value = next;
    sure.value = false;
  };
  const turn = (on: boolean) => void (r.id ? change("memory.rule.default", { id: r.id, on }) : change("memory.rule.switch", { mark: d.rulesMark, index: r.index, on }));
  const remove = async () => {
    if (await change("memory.rule.delete", { mark: d.rulesMark, index: r.index }, t("rules.notDeleted"))) refocus();
    else sure.value = false;
  };
  return (
    <Row open={open} onToggle={toggle} title={r.what} id={key} dim={!r.on}
      sub={r.on ? undefined : r.then === "ask" ? t("rules.offAsk") : t("rules.offBlock")}
      side={<Switch on={r.on} label={r.what} onChange={turn} />}>
      <p>{t(r.on ? `rules.does.${r.then}` : `rules.wouldDo.${r.then}`, { when: sayWhen(r) })}{r.also && t("rules.also", { text: r.also })}</p>
      {r.id ? <p class="m-meta">{t("rules.builtIn")}</p>
        : sure.value ? <Sure text={t("rules.delete")} yes={t("common.delete")} no={t("common.keep")} onYes={() => void remove()} onNo={() => (sure.value = false)} />
        : (
          <div class="m-actions">
            <Button icon={<Pencil size={14} />} onClick={() => setDraft(`rule:${d.page}:${same(r)}`, { page: d.page, kind: "rule", form: formOf(r), was: same(r) })}>{t("common.edit")}</Button>
            <Button look="danger" icon={<Trash2 size={14} />} onClick={() => (sure.value = true)}>{t("common.delete")}</Button>
          </div>
        )}
    </Row>
  );
}

// ---------- the editor ----------

function RuleEditor({ name, draft, data: d, rule }: { name: string; draft: RuleDraft; data: PageData; rule?: Rule }) {
  const f = draft.form;
  const box = useRef<HTMLDivElement>(null);
  const sure = useSignal(false);
  const busy = useSignal(false);
  useEffect(() => {
    box.current!.querySelector("input")!.focus({ preventScroll: true });
    box.current!.scrollIntoView({ block: "nearest" });
  }, []);
  const put = (part: Partial<RuleForm>) => setDraft(name, { ...draft, touched: true, form: { ...f, ...part } });
  const ready = f.what.trim() !== "" && f.names.length + f.keys.length > 0;
  const save = async () => {
    if (!ready || busy.value) return;
    busy.value = true;
    const done = await change("memory.rule.save", { mark: d.rulesMark, index: rule?.index, rule: f });
    busy.value = false;
    if (!done) return;
    setDraft(name, null);
    notice.value = d.title && !f.app ? { text: t("rules.savedForAll"), to: "prefs" } : { text: t("common.saved") };
    refocus(data.value?.rules?.filter((r) => !r.id && r.what === f.what.trim()).map((r) => `${d.page}:${same(r)}`)[0]);
  };
  const leave = () => {
    setDraft(name, null);
    refocus(rule && `${d.page}:${same(rule)}`);
  };
  const untouched = JSON.stringify(f) === (draft.was ?? JSON.stringify({ what: "", names: [], keys: [], app: d.title, then: "ask" }));
  return (
    <div class="m-editor" ref={box} onKeyDown={onSave(() => void save())}>
      {draft.was !== undefined && !rule && <div class="m-hint warn"><span>{t("rules.edit.gone")}</span></div>}
      <label>
        <span>{t("rules.edit.what")}</span>
        <input class="field" value={f.what} placeholder={t("rules.edit.whatExample")} onInput={(e) => put({ what: e.currentTarget.value })} />
      </label>
      <div class="m-pair">
        <div class="m-part">
          <span>{t("rules.edit.then")}</span>
          <Segments label={t("rules.edit.then")} value={f.then} options={[{ value: "ask", text: t("rules.edit.ask") }, { value: "block", text: t("rules.edit.block") }]} onChange={(then) => put({ then })} />
        </div>
        {d.title && (
          <div class="m-part">
            <span>{t("rules.edit.apps")}</span>
            <Segments label={t("rules.edit.apps")} value={f.app ? "one" : "all"} options={[{ value: "one", text: t("rules.edit.one", { app: d.name }).trimEnd() }, { value: "all", text: t("rules.edit.all") }]}
              onChange={(v) => put({ app: v === "one" ? d.title : undefined })} />
          </div>
        )}
      </div>
      <Words label={t("rules.edit.names")} words={f.names} placeholder={t("rules.edit.namesExample")} hint={t("rules.edit.namesAbout")}
        onChange={(names) => put({ names })} />
      <Words label={t("rules.edit.keys")} words={f.keys} say={sayKey} placeholder={t("rules.edit.keysExample")} record
        hint={t("rules.edit.keysAbout")} onChange={(keys) => put({ keys })} />
      {ready && <p class="m-gist">{t(f.app ? `rules.does.${f.then}In` : `rules.does.${f.then}`, { app: d.name, when: sayWhen(f) })}</p>}
      {sure.value
        ? <Sure text={t("common.dropEdits")} yes={t("common.discard")} no={t("common.keepEditing")} onYes={leave} onNo={() => (sure.value = false)} />
        : (
          <div class="m-actions">
            <Button look="primary" disabled={!ready} onClick={() => void save()}>{t("common.save")}</Button>
            <Button onClick={() => (untouched ? leave() : (sure.value = true))}>{t("common.cancel")}</Button>
            {!ready && <small>{t("rules.edit.missing")}</small>}
          </div>
        )}
    </div>
  );
}

const CODES: Record<string, string> = {
  Minus: "minus", Equal: "equal", Backquote: "grave", Space: "space", Escape: "esc", NumpadEnter: "enter", NumpadSubtract: "minus",
  ArrowUp: "up", ArrowDown: "down", ArrowLeft: "left", ArrowRight: "right",
  Comma: ",", Period: ".", Slash: "/", Semicolon: ";", Quote: "'", BracketLeft: "[", BracketRight: "]", Backslash: "\\",
};

/** The pressed combination, or null while only Ctrl and the like are down. By position, as Shift changes the character. */
function pressed(e: KeyboardEvent): string | null {
  if (["Control", "Shift", "Alt", "Meta"].includes(e.key)) return null;
  const key = CODES[e.code] ?? e.code.replace(/^(Key|Digit|Numpad)/, "").toLowerCase();
  return [e.ctrlKey && "ctrl", e.shiftKey && "shift", e.altKey && "alt", e.metaKey && "win", key].filter(Boolean).join("+");
}

/** Several short words, added one at a time. */
function Words(p: {
  label: string; hint: string; words: string[]; placeholder: string; say?: (word: string) => string;
  /** Lets the user press the keys instead of spelling them. */
  record?: boolean; onChange: (words: string[]) => void;
}) {
  const typed = useSignal("");
  const recording = useSignal(false);
  const input = useRef<HTMLInputElement>(null);
  const add = (text: string) => {
    const more = text.split(/[，,、；;\n]+/).map((w) => w.trim()).filter((w) => w && !p.words.includes(w));
    typed.value = "";
    if (more.length) p.onChange([...p.words, ...new Set(more)]);
  };
  const onKey = (e: KeyboardEvent) => {
    if (recording.value) {
      e.preventDefault();
      e.stopPropagation();
      const combo = pressed(e);
      if (combo === null) return;
      recording.value = false;
      add(combo);
    } else if (e.key === "Enter" && !e.ctrlKey && !e.isComposing) {
      e.preventDefault();
      add(typed.value);
    } else if (e.key === "Backspace" && typed.value === "" && p.words.length) {
      p.onChange(p.words.slice(0, -1));
    }
  };
  return (
    <div class="m-part">
      <span>{p.label}</span>
      <div class="m-words-field" role="group" aria-label={p.label}>
        {p.words.map((w) => (
          <span class="m-word" key={w}>
            {p.say?.(w) ?? w}
            <button type="button" aria-label={t("rules.edit.remove", { word: p.say?.(w) ?? w })} onClick={() => (p.onChange(p.words.filter((x) => x !== w)), input.current?.focus())}><X size={12} /></button>
          </span>
        ))}
        <input ref={input} aria-label={p.label} readOnly={recording.value} value={recording.value ? "" : typed.value}
          placeholder={recording.value ? t("rules.edit.press") : p.words.length ? t("rules.edit.another") : p.placeholder}
          onInput={(e) => (typed.value = e.currentTarget.value)} onKeyDown={onKey}
          onBlur={() => ((recording.value = false), add(typed.value))} />
        {p.record && (
          <Button look="quiet" icon={<Keyboard size={14} />} aria-pressed={recording.value}
            onMouseDown={(e) => e.preventDefault()}
            onClick={() => ((recording.value = !recording.value), input.current?.focus())}>{t("rules.edit.record")}</Button>
        )}
      </div>
      <small>{p.hint}</small>
    </div>
  );
}
