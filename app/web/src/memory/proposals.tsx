import { useSignal } from "@preact/signals";
import { rich, t } from "../text";
import { Button, Markdown } from "../ui";
import { change, drafts, notice, pending, type Proposal, setDraft } from "./data";
import { Empty, onSave, refocus } from "./parts";

/** What the assistant would like to remember. Nothing is remembered, and nothing goes away, until the user decides. */
export function Proposals() {
  const all = pending.value;
  if (!all) return null;
  return (
    <>
      <p class="m-lead">{t("memory.proposals.lead")}</p>
      {all.length === 0 ? <Empty>{t("memory.proposals.empty")}</Empty>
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
    const done = await change("memory.decide", { name: p.name, mark: p.mark, yes, text: yes ? editing : undefined }, t("memory.conflict.decide"));
    busy.value = false;
    if (!done) return;
    setDraft(key, null);
    notice.value = yes ? { text: t("memory.proposals.done", { where: p.where ?? "" }), to: done.path } : { text: t("memory.proposals.skipped") };
    refocus();
  };
  const at = /^(\d{4})(\d{2})(\d{2})-/.exec(p.name);
  return (
    <li class="m-proposal">
      <p class="m-place">{p.where ? rich("memory.proposals.place", { where: <b>{p.where}</b> }) : <b>{t("memory.proposals.partial")}</b>}{at && <span class="m-meta">{at[1]}-{at[2]}-{at[3]}</span>}</p>
      {editing === undefined ? <Markdown text={p.text} /> : (
        <textarea class="field" aria-label={t("memory.proposals.text")} value={editing} ref={(el) => void (el && !el.dataset.met && ((el.dataset.met = "1"), el.focus()))}
          onKeyDown={onSave(() => void decide(true))}
          onInput={(e) => setDraft(key, { page: "proposals", kind: "proposal", touched: true, text: e.currentTarget.value })} />
      )}
      {p.why && <p class="m-meta">{t("memory.proposals.why", { why: p.why })}</p>}
      <div class="m-actions">
        {p.where && <Button look="primary" disabled={editing?.trim() === ""} onClick={() => void decide(true)}>{t("memory.proposals.yes")}</Button>}
        {p.where && (editing === undefined
          ? <Button look="quiet" onClick={() => setDraft(key, { page: "proposals", kind: "proposal", text: p.text })}>{t("common.edit")}</Button>
          : <Button onClick={() => setDraft(key, null)}>{t("common.cancel")}</Button>)}
        {(editing === undefined || !p.where) && <Button look="quiet" onClick={() => void decide(false)}>{t("memory.proposals.no")}</Button>}
      </div>
    </li>
  );
}
