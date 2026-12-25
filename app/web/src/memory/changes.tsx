import { useSignal } from "@preact/signals";
import { Undo2 } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { request } from "../link";
import type { DiffLine } from "../protocol";
import { rich, t } from "../text";
import { Button, Diff } from "../ui";
import { answering, change, changes, chatOn, type DraftChange, type DraftRule, notice, page as shown, select } from "./data";
import { refocus, Sure } from "./parts";
import { called, loosened, sayWhen } from "./say";

const undo = (ref?: string) => void request("memory.undo", { ref });

const describe = (r: DraftRule) => t(r.app ? `rules.short.${r.then}In` : `rules.short.${r.then}`, { app: called(r), when: sayWhen(r) });

/** What a change makes of a rule, besides switching it. */
function ruleLines({ was, now }: DraftChange): DiffLine[] {
  const lines: DiffLine[] = [];
  const put = (a?: string, b?: string) => {
    if (a === b) return;
    if (a) lines.push({ op: "del", text: a });
    if (b) lines.push({ op: "add", text: b });
  };
  if (was && now) put(was.what, now.what);
  if (now) put(was && describe(was), describe(now));
  return lines;
}

/** A memory or rule the assistant changed, in its place in the list, until the user saves or undoes it. */
export function ChangeRow({ change: c, title, away }: { change: DraftChange; title?: string; /** Kept on another page. */ away?: boolean }) {
  const row = useRef<HTMLLIElement>(null);
  // Only as it comes in; whoever looks at the page later starts at its top.
  useEffect(() => {
    if (chatOn(shown.value!).busy) row.current!.scrollIntoView({ block: "nearest" });
  }, []);
  const less = c.kind === "rule" ? loosened(c.was, c.now) : null;
  const woken = c.was && c.now && !c.was.on && c.now.on;
  const all = c.lines ?? ruleLines(c);
  const lines = c.op === "add" && all.length === 1 && !title && all[0].text === c.title ? [] : all;   // said by the title
  return (
    <li ref={row} class={`m-row m-change ${c.op} ${less ? "less" : ""}`}>
      <div class="m-head">
        <span class="m-words"><span class="m-title">{title ?? c.title}</span></span>
        {away && <span class="m-tags"><span class="tag">{c.where}</span></span>}
        <Button look="quiet" icon={<Undo2 size={14} />} label={t("memory.changes.undoOne")} aria-label={t(`memory.changes.undoThis.${c.op}`, { title: c.title })}
          disabled={!!answering()} onClick={() => (undo(c.ref), refocus())} />
      </div>
      {(less || woken || (lines.length > 0 && c.op !== "delete")) && (
        <div class="m-more">
          {c.op !== "delete" && lines.length > 0 && <Diff lines={lines} />}
          {less && <p>{less}</p>}
          {woken && <p>{t("memory.changes.woken")}</p>}
        </div>
      )}
    </li>
  );
}

/** Under the page as long as there are changes to save, on whatever page they are. */
export function ChangeBar({ at }: { at: string }) {
  const sure = useSignal(false);
  const saving = useSignal(false);
  const all = changes.value;
  if (all.length === 0) return null;
  const waiting = answering();
  const busy = !!waiting || saving.value;
  const less = all.filter((c) => c.kind === "rule" && loosened(c.was, c.now)).length;
  const elsewhere = [...new Map(all.filter((c) => c.page !== at && !(at.startsWith("app:") && c.kind === "rule" && c.page === "prefs")).map((c) => [c.page, c.where]))];
  const save = async () => {
    saving.value = true;
    const done = await change("memory.commit", {}, t("memory.conflict.commit"));
    saving.value = false;
    if (!done) return;
    notice.value = { text: t("common.saved") };
    refocus();
  };
  if (sure.value && !busy)
    return (
      <div class="m-bar">
        <Sure text={t("memory.changes.dropTitle", { count: all.length })} yes={t("memory.changes.dropAll")} no={t("common.cancel")} onYes={() => (undo(), (sure.value = false), refocus())} onNo={() => (sure.value = false)} />
      </div>
    );
  return (
    <div class="m-bar m-changes">
      <span class="m-grow">
        {t("memory.changes.unsaved", { count: all.length })}{less > 0 && <span class="m-less">{t("memory.changes.loosened", { count: less })}</span>}
        {waiting && waiting !== at && <span class="m-elsewhere">{rich("memory.changes.answering", { look: <button type="button" onClick={() => select(waiting)}>{t("common.look")}</button> })}</span>}
        {elsewhere.length > 0 && <span class="m-elsewhere">{rich("memory.changes.elsewhere", { pages: elsewhere.map(([page, name]) => <button key={page} type="button" onClick={() => select(page)}>{name}</button>) })}</span>}
      </span>
      <Button disabled={busy} onClick={() => (all.length > 1 ? (sure.value = true) : (undo(), refocus()))}>{t("common.discard")}</Button>
      <Button look="primary" disabled={busy} onClick={() => void save()}>{t("common.save")}</Button>
    </div>
  );
}
