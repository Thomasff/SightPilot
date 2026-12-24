import { signal, useSignal } from "@preact/signals";
import { Pencil, Plus, Trash2 } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { request } from "../link";
import { Button, Markdown } from "../ui";
import { ChangeRow } from "./changes";
import { change, changes, data, type Draft, drafts, draftsOn, type Entry, entryOf, notice, type PageData, setDraft, setReview, type Offer } from "./data";
import { Empty, onSave, refocus, Row, Section, Sure } from "./parts";

type EntryDraft = Extract<Draft, { kind: "entry" }>;

const opened = signal<ReadonlySet<string>>(new Set());
const FROM = { preinstalled: "预装", self: "自记", user: "你写的" };
// The model is told this much of each at first: the first line of an entry, the whole of the preferences.
const LINE_CHARS = 60;
const PREFS_CHARS = 1500;

const split = (text: string) => {
  const at = text.indexOf("\n");
  return at < 0 ? { title: text, body: "" } : { title: text.slice(0, at), body: text.slice(at + 1) };
};
const keyOf = (page: string, group: string, e?: Entry) => (e ? `entry:${e.id}` : `new:${page}:${group}`);

function edit(page: string, group: Entry["kind"], e?: Entry) {
  setDraft(keyOf(page, group, e), {
    page, kind: "entry", group, ...(e ? split(e.text) : { title: "", body: "" }),
    ...(e && { was: { id: e.id, path: e.path, text: e.text } }),
  });
}

/** Shows what restoring would change; nothing is written yet. */
export async function restore(page: string, path?: string) {
  try {
    const offer = await request<Offer>("memory.restore", { page, path });
    if (offer.files.length) setReview(page, offer);
    else notice.value = { text: "预装内容都还是原样，没有要恢复的。" };
  } catch (e) {
    notice.value = { text: (e as Error).message, bad: true };
  }
}

/** A list of entries of one kind, with the editors of those being worked on. */
export function Entries(p: { data: PageData; group: Entry["kind"]; title: string; add: string; empty: string }) {
  const { page, entries, canAdd } = p.data;
  const shown = entries.filter((e) => page === "flows" || e.kind === p.group);
  const mine = draftsOn(page).filter((x): x is [string, EntryDraft] => x[1].kind === "entry" && x[1].group === p.group);
  const placed = mine.map(([key, d]) => ({ key, d, entry: entryOf(d, entries) }));
  const loose = placed.filter((x) => !x.entry);
  const adding = drafts.value[keyOf(page, p.group)];
  const wanted = changes.value.filter((c) => c.kind === "entry" && c.page === page);
  const added = wanted.filter((c) => !c.key && (page === "flows" || c.group === p.group));
  return (
    <Section title={p.title} action={canAdd && (
      <Button look="quiet" icon={<Plus size={14} />} disabled={!!adding} onClick={() => edit(page, p.group)}>{p.add}</Button>
    )}>
      {shown.length + loose.length + added.length === 0
        ? <Empty>{canAdd ? p.empty : "让助手在这个软件里做过一次任务后，就可以在这里添加。"}</Empty>
        : (
          <ul class="m-list">
            {loose.map((x) => <li key={x.key} class="m-row open"><Editor name={x.key} draft={x.d} /></li>)}
            {added.map((c) => <ChangeRow key={c.ref} change={c} />)}
            {shown.map((e) => {
              const at = placed.find((x) => x.entry?.id === e.id);
              const c = wanted.find((c) => c.key === e.id);
              return [
                at && <li key={e.id} class="m-row open"><Editor name={at.key} draft={at.d} entry={e} /></li>,
                c ? <ChangeRow key={c.ref} change={c} /> : !at && <EntryRow key={e.id} page={page} entry={e} group={p.group} />,
              ];
            })}
          </ul>
        )}
    </Section>
  );
}

function EntryRow({ page, entry: e, group }: { page: string; entry: Entry; group: Entry["kind"] }) {
  const open = opened.value.has(e.id);
  const sure = useSignal(false);
  const toggle = () => {
    const next = new Set(opened.value);
    if (!next.delete(e.id)) next.add(e.id);
    opened.value = next;
    sure.value = false;
    if (!open && e.fresh) void change("memory.seen", { page, id: e.id });
  };
  const remove = async () => {
    if (await change("memory.delete", { id: e.id, path: e.path, mark: e.mark }, "这一条刚在别处被改过，已重新读取，没有删除。")) refocus();
    else sure.value = false;
  };
  const { body } = split(e.text);
  return (
    <Row open={open} onToggle={toggle} title={e.title} id={e.id} tags={
      <>
        {e.fresh && <span class="tag new">新</span>}
        {e.changed === "outdated" && <span class="tag warn">有新版</span>}
        {e.changed === "edited" && <span class="tag">已改过</span>}
        <span class="tag">{FROM[e.from]}</span>
      </>
    }>
      {body.trim() && <Markdown text={body} />}
      {e.changed === "outdated" && (
        <div class="m-hint warn">
          <span>你改过这一条，软件升级后又有了新的说明，所以没有自动更新。</span>
          <Button onClick={() => void restore(page, e.path)}>看看新版</Button>
          <Button onClick={() => void change("memory.keep", { path: e.path })}>保留我的</Button>
        </div>
      )}
      <p class="m-meta">
        {e.from === "self" ? `助手在 ${e.date} 自己记下的` : e.from === "preinstalled" ? (e.changed ? "软件自带，你改过" : "软件自带") : "你写的，或你同意记下的"}
        <span class="m-path">{e.path.split("/").at(-1)}</span>
      </p>
      {sure.value
        ? <Sure text={e.from === "preinstalled" ? "删除这一条？以后可以用“恢复预装内容”找回。" : "删除这一条？删除后不能恢复。"} yes="删除" no="不删" onYes={() => void remove()} onNo={() => (sure.value = false)} />
        : (
          <div class="m-actions">
            <Button icon={<Pencil size={14} />} onClick={() => edit(page, group, e)}>编辑</Button>
            {e.changed && <Button onClick={() => void restore(page, e.path)}>恢复原样</Button>}
            <Button look="danger" icon={<Trash2 size={14} />} onClick={() => (sure.value = true)}>删除</Button>
          </div>
        )}
    </Row>
  );
}

/** Edits one entry, or all preferences as one text. */
function Editor({ name, draft: d, entry }: { name: string; draft: EntryDraft; entry?: Entry }) {
  const whole = d.page === "prefs";
  const sure = useSignal(false);
  const busy = useSignal(false);
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const first = box.current!.querySelector("textarea")!;
    first.focus({ preventScroll: true });
    first.setSelectionRange(first.value.length, first.value.length);
    box.current!.scrollIntoView({ block: "nearest" });
  }, []);
  const text = whole ? d.body : d.body.trim() ? `${d.title}\n${d.body}` : d.title;
  const before = d.was?.text ?? "";
  const moved = entry && entry.text !== before;
  const save = async () => {
    if (busy.value || !text.trim()) return;
    busy.value = true;
    const done = await change("memory.save", entry ? { id: entry.id, path: entry.path, mark: entry.mark, text } : { page: d.page, kind: d.group, text });
    busy.value = false;
    if (!done) return;
    setDraft(name, null);
    notice.value = { text: "已保存。" };
    refocus(data.value?.entries.find((e) => e.text === text.trim())?.id);
  };
  const leave = () => {
    setDraft(name, null);
    refocus(entry?.id);
  };
  const put = (part: Partial<EntryDraft>) => setDraft(name, { ...d, ...part, touched: true } as EntryDraft);
  const length = [...text.trim()].length;
  return (
    <div class="m-editor" ref={box} onKeyDown={onSave(() => void save())}>
      {moved && (
        <div class="m-hint warn stack">
          <span>你编辑的时候，这里在别处被改成了下面这样。保存会用你写的换掉它。</span>
          <Markdown text={entry.text} />
        </div>
      )}
      {d.was && !entry && <div class="m-hint warn"><span>原来那一条已经不在了，保存会新加一条。</span></div>}
      {!whole && (
        <label>
          <span>一句话概括</span>
          <textarea class="field one" rows={1} value={d.title} placeholder="例如：冻结窗格在“视图”选项卡里"
            onInput={(e) => put({ title: e.currentTarget.value.replace(/\s*\n\s*/g, " ") })}
            onKeyDown={(e) => e.key === "Enter" && !e.ctrlKey && !e.isComposing && e.preventDefault()} />
          <small class={[...d.title].length > LINE_CHARS ? "over" : ""}>
            {[...d.title].length > LINE_CHARS ? `超过 ${LINE_CHARS} 字的部分，助手一开始看不到。` : "助手先只看到这一句，写清楚什么时候用得上。"}
          </small>
        </label>
      )}
      <label>
        <span>{whole ? "偏好" : "具体内容（可以不写）"}</span>
        <textarea class="field" value={d.body} placeholder={whole ? "例如：回答用中文，先说结论" : undefined} onInput={(e) => put({ body: e.currentTarget.value })} />
        {whole && <small class={length > PREFS_CHARS ? "over" : ""}>{length > PREFS_CHARS ? `现在 ${length} 字。助手每次只看前 ${PREFS_CHARS} 字，后面的可能会漏掉。` : `${length} 字。助手每次都会看到，最多 ${PREFS_CHARS} 字。`}</small>}
        {entry?.from === "preinstalled" && !entry.changed && <small>改过以后，软件升级不会再更新这一条。随时可以恢复原样。</small>}
      </label>
      {sure.value
        ? <Sure text="放弃没保存的修改？" yes="放弃" no="继续编辑" onYes={leave} onNo={() => (sure.value = false)} />
        : (
          <div class="m-actions">
            <Button look="primary" disabled={!text.trim()} onClick={() => void save()}>保存</Button>
            <Button onClick={() => (text.trim() === before.trim() ? leave() : (sure.value = true))}>取消</Button>
          </div>
        )}
    </div>
  );
}

/** The preferences: one text, always told to the model in full. */
export function Prefs({ data: d }: { data: PageData }) {
  const entry = d.entries[0];
  const [name, draft] = (draftsOn("prefs").find(([, x]) => x.kind === "entry") ?? []) as [string?, EntryDraft?];
  const wanted = changes.value.find((c) => c.kind === "entry" && c.page === "prefs");
  const start = () => setDraft(keyOf("prefs", "preference", entry), {
    page: "prefs", kind: "entry", group: "preference", title: "", body: entry?.text ?? "",
    ...(entry && { was: { id: entry.id, path: entry.path, text: entry.text } }),
  });
  return (
    <Section title="偏好" about="不管用哪个软件，助手都会照做"
      action={!draft && !wanted && <Button look="quiet" icon={<Pencil size={14} />} onClick={start}>编辑</Button>}>
      {draft && <div class="m-list"><Editor name={name!} draft={draft} entry={entry} /></div>}
      {wanted ? <ul class="m-list"><ChangeRow change={wanted} title="偏好" /></ul>
        : draft ? null : entry ? (
          <div class="m-list m-doc">
            <Markdown text={entry.text} />
            {[...entry.text].length > PREFS_CHARS && <p class="m-hint warn">内容超过 {PREFS_CHARS} 字，助手每次只看前面的部分，后面的可能会漏掉。</p>}
          </div>
        ) : <Empty>还没有。可以写上你的习惯、常找的人，例如“回答用中文，先说结论”。</Empty>}
    </Section>
  );
}

export function freshOn() {
  return data.value?.entries.filter((e) => e.fresh).length ?? 0;
}
