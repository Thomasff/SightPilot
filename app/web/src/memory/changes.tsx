import { useSignal } from "@preact/signals";
import { Undo2 } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { request } from "../link";
import type { DiffLine } from "../protocol";
import { Button, Diff } from "../ui";
import { answering, change, changes, chatOn, type DraftChange, type DraftRule, notice, page as shown, select } from "./data";
import { refocus, Sure } from "./parts";
import { OPS } from "./review";
import { loosened, sayThen, sayWhen } from "./say";

const undo = (ref?: string) => void request("memory.undo", { ref });

const describe = (r: DraftRule) => `${r.app ? `在“${r.app}”里` : "在所有软件里"}要${sayWhen(r)}，${sayThen[r.then]}`;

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
        <Button look="quiet" icon={<Undo2 size={14} />} label="撤销这处改动" aria-label={`撤销${OPS[c.op]}：“${c.title}”`}
          disabled={!!answering()} onClick={() => (undo(c.ref), refocus())} />
      </div>
      {(less || woken || (lines.length > 0 && c.op !== "delete")) && (
        <div class="m-more">
          {c.op !== "delete" && lines.length > 0 && <Diff lines={lines} />}
          {less && <p>{less}</p>}
          {woken && <p>重新打开，保存后这条规则恢复生效。</p>}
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
    const done = await change("memory.commit", {}, "有的内容刚在别处被改过，对它的改动已经撤掉，其余的还没有保存。看一眼再保存。");
    saving.value = false;
    if (!done) return;
    notice.value = { text: "已保存。" };
    refocus();
  };
  if (sure.value && !busy)
    return (
      <div class="m-bar">
        <Sure text={`放弃这 ${all.length} 处改动？`} yes="全部放弃" no="先不" onYes={() => (undo(), (sure.value = false), refocus())} onNo={() => (sure.value = false)} />
      </div>
    );
  return (
    <div class="m-bar m-changes">
      <span class="m-grow">
        {all.length} 处改动还没保存{less > 0 && <span class="m-less">，其中 {less} 处放宽了规则</span>}
        {waiting && waiting !== at && <span class="m-elsewhere">助手还在别的页回答，说完就能保存。<button type="button" onClick={() => select(waiting)}>去看看</button></span>}
        {elsewhere.length > 0 && <span class="m-elsewhere">不在这一页的：{elsewhere.map(([page, name]) => <button key={page} type="button" onClick={() => select(page)}>{name}</button>)}</span>}
      </span>
      <Button disabled={busy} onClick={() => (all.length > 1 ? (sure.value = true) : (undo(), refocus()))}>放弃</Button>
      <Button look="primary" disabled={busy} onClick={() => void save()}>保存</Button>
    </div>
  );
}
