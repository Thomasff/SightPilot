import { useSignal } from "@preact/signals";
import { Pencil } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { t } from "../text";
import { Button } from "../ui";
import { ChangeRow } from "./changes";
import { change, changes, type Draft, draftsOn, notice, type PageData, setDraft } from "./data";
import { Empty, onSave, refocus, Section, Sure } from "./parts";

type WordsDraft = Extract<Draft, { kind: "words" }>;

const listed = (text: string) => text.split("\n").map((w) => w.trim()).filter(Boolean);

/** Names and terms for the speech recognizer, one a line. */
export function Words({ data: d }: { data: PageData }) {
  const key = `words:${d.page}`;
  const app = d.page.startsWith("app:");
  const draft = draftsOn(d.page).find(([, x]) => x.kind === "words")?.[1] as WordsDraft | undefined;
  const wanted = changes.value.find((c) => c.kind === "words" && c.page === d.page);
  const now = (d.words ?? []).join("\n");
  const unused = new Set(d.wordsUnused);
  const can = !app || d.canAdd || !!now;
  return (
    <Section title={t("words.title")} about={t("words.about")}
      action={can && !d.wordsBad && !draft && !wanted && (
        <Button look="quiet" icon={<Pencil size={14} />} onClick={() => setDraft(key, { page: d.page, kind: "words", text: now, was: now })}>{t("common.edit")}</Button>
      )}>
      {d.wordsBad ? <div class="m-hint bad"><span>{t("common.sentence", { text: d.wordsBad })}</span></div> : (
        <>
          {draft && <div class="m-list"><Editor name={key} draft={draft} data={d} now={now} /></div>}
          {wanted ? <ul class="m-list"><ChangeRow change={wanted} title={t("words.title")} /></ul>
            : draft ? null : now ? (
              <div class="m-list m-doc">
                <ul class="m-vocab">{d.words!.map((w) => <li key={w} class={unused.has(w) ? "tag off" : "tag"}>{w}</li>)}</ul>
                {unused.size > 0 && <p class="m-hint warn">{t(app ? "words.unusedApp" : "words.unused", { count: unused.size })}</p>}
              </div>
            ) : (
              <Empty>{!can ? t("memory.notYet")
                : app ? t("words.emptyApp", { app: d.name })
                  : t("words.empty")}</Empty>
            )}
        </>
      )}
    </Section>
  );
}

function Editor({ name, draft: d, data, now }: { name: string; draft: WordsDraft; data: PageData; now: string }) {
  const sure = useSignal(false);
  const busy = useSignal(false);
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const area = box.current!.querySelector("textarea")!;
    area.focus({ preventScroll: true });
    area.setSelectionRange(area.value.length, area.value.length);
    box.current!.scrollIntoView({ block: "nearest" });
  }, []);
  const same = listed(d.text).join("\n") === d.was;
  const save = async () => {
    if (busy.value) return;
    busy.value = true;
    const done = await change("memory.words.save", { page: d.page, mark: data.wordsMark, words: listed(d.text) });
    busy.value = false;
    if (!done) return;
    setDraft(name, null);
    notice.value = { text: t("common.saved") };
    refocus();
  };
  const leave = () => {
    setDraft(name, null);
    refocus();
  };
  return (
    <div class="m-editor" ref={box} onKeyDown={onSave(() => void save())}>
      {now !== d.was && <div class="m-hint warn"><span>{t("words.moved", { now: now ? now.replaceAll("\n", t("common.comma")) : t("words.none") })}</span></div>}
      <label>
        <span>{t("words.how")}</span>
        <textarea class="field" value={d.text} placeholder={t("words.example")} onInput={(e) => setDraft(name, { ...d, touched: true, text: e.currentTarget.value })} />
        <small>{t("words.order")}</small>
      </label>
      {sure.value
        ? <Sure text={t("common.dropEdits")} yes={t("common.discard")} no={t("common.keepEditing")} onYes={leave} onNo={() => (sure.value = false)} />
        : (
          <div class="m-actions">
            <Button look="primary" onClick={() => void save()}>{t("common.save")}</Button>
            <Button onClick={() => (same ? leave() : (sure.value = true))}>{t("common.cancel")}</Button>
          </div>
        )}
    </div>
  );
}
