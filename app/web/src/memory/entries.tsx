import { signal, useSignal } from "@preact/signals";
import { Pencil, Plus, Trash2 } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { request } from "../link";
import { t } from "../text";
import { Button, Markdown } from "../ui";
import { ChangeRow } from "./changes";
import { change, changes, data, type Draft, drafts, draftsOn, type Entry, entryOf, notice, type PageData, setDraft, setReview, type Offer } from "./data";
import { Empty, onSave, refocus, Row, Section, Sure } from "./parts";

type EntryDraft = Extract<Draft, { kind: "entry" }>;

const opened = signal<ReadonlySet<string>>(new Set());
// The model is told this much of each at first: the first line of an entry, the whole of the preferences.
const LINE_CHARS = 80;
// As Lessons.cs: with MANY the model puts some away; the user is asked to look through them before that.
const ENOUGH = 100, MANY = 120;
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
    else notice.value = { text: t("memory.review.none") };
  } catch (e) {
    notice.value = { text: (e as Error).message, bad: true };
  }
}

/** A list of entries of one kind, with the editors of those being worked on. */
export function Entries(p: { data: PageData; group: Entry["kind"]; title: string; add: string; empty: string }) {
  const { page, entries, canAdd } = p.data;
  const all = entries.filter((e) => page === "flows" || e.kind === p.group);
  const count = entries.filter((e) => !e.shelved).length;
  const mine = draftsOn(page).filter((x): x is [string, EntryDraft] => x[1].kind === "entry" && x[1].group === p.group);
  const placed = mine.map(([key, d]) => ({ key, d, entry: entryOf(d, entries) }));
  const loose = placed.filter((x) => !x.entry);
  const adding = drafts.value[keyOf(page, p.group)];
  const wanted = changes.value.filter((c) => c.kind === "entry" && c.page === page);
  // What is about to change is shown among the others, or it would be saved unseen.
  const away = (e: Entry) => e.shelved && !wanted.some((c) => c.key === e.id);
  const shown = all.filter((e) => !away(e)), shelved = all.filter(away);
  const added = wanted.filter((c) => !c.key && (page === "flows" || c.group === p.group));
  return (
    <Section title={p.title} action={canAdd && (
      <Button look="quiet" icon={<Plus size={14} />} disabled={!!adding} onClick={() => edit(page, p.group)}>{p.add}</Button>
    )}>
      {p.group === "experience" && count >= ENOUGH && <p class="m-hint warn">{t("memory.tips.many", { count, limit: MANY })}</p>}
      {shown.length + loose.length + added.length === 0
        ? <Empty>{canAdd ? p.empty : t("memory.notYet")}</Empty>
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
      {shelved.length > 0 && (
        <details class="m-shelf">
          <summary>{t("memory.shelf.title", { count: shelved.length })}</summary>
          <p class="m-meta">{t("memory.shelf.about")}</p>
          <ul class="m-list">{shelved.map((e) => <EntryRow key={e.id} page={page} entry={e} group={p.group} />)}</ul>
        </details>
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
    if (await change("memory.delete", { id: e.id, path: e.path, mark: e.mark }, t("memory.conflict.delete"))) refocus();
    else sure.value = false;
  };
  const { body } = split(e.text);
  return (
    <Row open={open} onToggle={toggle} title={e.title} id={e.id} tags={
      <>
        {e.fresh && <span class="tag new">{t("memory.entry.new")}</span>}
        {e.changed === "outdated" && <span class="tag warn">{t("memory.entry.outdated")}</span>}
        {e.changed === "edited" && <span class="tag">{t("memory.entry.edited")}</span>}
      </>
    }>
      {body.trim() && <Markdown text={body} />}
      {e.changed === "outdated" && (
        <div class="m-hint warn">
          <span>{t("memory.entry.outdatedAbout")}</span>
          <Button onClick={() => void restore(page, e.path)}>{t("memory.entry.seeNew")}</Button>
          <Button onClick={() => void change("memory.keep", { path: e.path })}>{t("memory.entry.keepMine")}</Button>
        </div>
      )}
      <p class="m-meta">
        {e.from === "self" ? t("memory.entry.fromSelf", { date: e.date ?? "" }) : e.from === "preinstalled" ? (e.changed ? t("memory.entry.fromAppEdited") : t("memory.entry.fromApp")) : t("memory.entry.fromUser")}
        <span class="m-path">{e.path.split("/").at(-1)}</span>
      </p>
      {sure.value
        ? <Sure text={e.from === "preinstalled" ? t("memory.entry.deleteOwn") : t("memory.entry.delete")} yes={t("common.delete")} no={t("common.keep")} onYes={() => void remove()} onNo={() => (sure.value = false)} />
        : (
          <div class="m-actions">
            {e.shelved
              ? <Button onClick={() => void change("memory.unshelve", { path: e.path, mark: e.mark })}>{t("memory.shelf.back")}</Button>
              : <Button icon={<Pencil size={14} />} onClick={() => edit(page, group, e)}>{t("common.edit")}</Button>}
            {e.changed && <Button onClick={() => void restore(page, e.path)}>{t("memory.entry.restore")}</Button>}
            <Button look="danger" icon={<Trash2 size={14} />} onClick={() => (sure.value = true)}>{t("common.delete")}</Button>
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
    notice.value = { text: t("common.saved") };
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
          <span>{t("memory.edit.moved")}</span>
          <Markdown text={entry.text} />
        </div>
      )}
      {d.was && !entry && <div class="m-hint warn"><span>{t("memory.edit.gone")}</span></div>}
      {!whole && (
        <label>
          <span>{t("memory.edit.title")}</span>
          <textarea class="field one" rows={1} value={d.title} placeholder={t("memory.edit.titleExample")}
            onInput={(e) => put({ title: e.currentTarget.value.replace(/\s*\n\s*/g, " ") })}
            onKeyDown={(e) => e.key === "Enter" && !e.ctrlKey && !e.isComposing && e.preventDefault()} />
          <small class={[...d.title].length > LINE_CHARS ? "over" : ""}>
            {[...d.title].length > LINE_CHARS ? t("memory.edit.titleLong", { limit: LINE_CHARS }) : t("memory.edit.titleAbout")}
          </small>
        </label>
      )}
      <label>
        <span>{whole ? t("memory.prefs.title") : t("memory.edit.body")}</span>
        <textarea class="field" value={d.body} placeholder={whole ? t("memory.edit.prefsExample") : undefined} onInput={(e) => put({ body: e.currentTarget.value })} />
        {whole && <small class={length > PREFS_CHARS ? "over" : ""}>{length > PREFS_CHARS ? t("memory.edit.prefsLong", { count: length, limit: PREFS_CHARS }) : t("memory.edit.prefsLength", { count: length, limit: PREFS_CHARS })}</small>}
        {entry?.from === "preinstalled" && !entry.changed && <small>{t("memory.edit.ownAbout")}</small>}
      </label>
      {sure.value
        ? <Sure text={t("common.dropEdits")} yes={t("common.discard")} no={t("common.keepEditing")} onYes={leave} onNo={() => (sure.value = false)} />
        : (
          <div class="m-actions">
            <Button look="primary" disabled={!text.trim()} onClick={() => void save()}>{t("common.save")}</Button>
            <Button onClick={() => (text.trim() === before.trim() ? leave() : (sure.value = true))}>{t("common.cancel")}</Button>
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
    <Section title={t("memory.prefs.title")} about={t("memory.prefs.about")}
      action={!draft && !wanted && <Button look="quiet" icon={<Pencil size={14} />} onClick={start}>{t("common.edit")}</Button>}>
      {draft && <div class="m-list"><Editor name={name!} draft={draft} entry={entry} /></div>}
      {wanted ? <ul class="m-list"><ChangeRow change={wanted} title={t("memory.prefs.title")} /></ul>
        : draft ? null : entry ? (
          <div class="m-list m-doc">
            <Markdown text={entry.text} />
            {[...entry.text].length > PREFS_CHARS && <p class="m-hint warn">{t("memory.prefs.long", { limit: PREFS_CHARS })}</p>}
          </div>
        ) : <Empty>{t("memory.prefs.empty")}</Empty>}
    </Section>
  );
}

export function freshOn() {
  return data.value?.entries.filter((e) => e.fresh).length ?? 0;
}
