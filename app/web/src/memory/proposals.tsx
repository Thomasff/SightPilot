import { useSignal } from "@preact/signals";
import { Button, Markdown } from "../ui";
import { change, drafts, notice, pending, type Proposal, setDraft } from "./data";
import { Empty, onSave, refocus } from "./parts";

/** What the assistant would like to remember. Nothing is remembered, and nothing goes away, until the user decides. */
export function Proposals() {
  const all = pending.value;
  if (!all) return null;
  return (
    <>
      <p class="m-lead">助手觉得以后用得上的内容。你同意了才会记住，不处理就一直留着。</p>
      {all.length === 0 ? <Empty>没有等你确认的内容。</Empty>
        : <ul class="m-list">{all.map((p) => <Item key={p.name} proposal={p} />)}</ul>}
    </>
  );
}

function Item({ proposal: p }: { proposal: Proposal }) {
  const busy = useSignal(false);
  const key = `proposal:${p.name}`;
  const draft = drafts.value[key];
  const editing = draft?.kind === "proposal" ? draft.text : undefined;
  const decide = async (yes: boolean) => {
    if (busy.value) return;
    busy.value = true;
    const done = await change("memory.decide", { name: p.name, mark: p.mark, yes, text: yes ? editing : undefined }, "这一条刚在别处被改过或处理过，已重新读取。");
    busy.value = false;
    if (!done) return;
    setDraft(key, null);
    notice.value = yes ? { text: `已记到“${p.where}”。`, to: done.path } : { text: "好，不记。" };
    refocus();
  };
  const at = /^(\d{4})(\d{2})(\d{2})-/.exec(p.name);
  return (
    <li class="m-proposal">
      <p class="m-place">{p.where ? <>记到 <b>{p.where}</b></> : <b>这条写得不完整，没法直接记下</b>}{at && <span class="m-meta">{at[1]}-{at[2]}-{at[3]}</span>}</p>
      {editing === undefined ? <Markdown text={p.text} /> : (
        <textarea class="field" aria-label="要记的内容" value={editing} ref={(el) => void (el && !el.dataset.met && ((el.dataset.met = "1"), el.focus()))}
          onKeyDown={onSave(() => void decide(true))}
          onInput={(e) => setDraft(key, { page: "proposals", kind: "proposal", touched: true, text: e.currentTarget.value })} />
      )}
      {p.why && <p class="m-meta">因为：{p.why}</p>}
      <div class="m-actions">
        {p.where && <Button look="primary" disabled={editing?.trim() === ""} onClick={() => void decide(true)}>记住</Button>}
        {p.where && (editing === undefined
          ? <Button look="quiet" onClick={() => setDraft(key, { page: "proposals", kind: "proposal", text: p.text })}>编辑</Button>
          : <Button onClick={() => setDraft(key, null)}>取消</Button>)}
        {(editing === undefined || !p.where) && <Button look="quiet" onClick={() => void decide(false)}>不记</Button>}
      </div>
    </li>
  );
}
