import { ArrowRight, Check, ChevronDown, ChevronRight, CircleCheck, Ellipsis, FileX, Folder, FolderInput, GitFork, ListChecks, Minus, Pencil, Pin, PinOff, Plus, Search, SquarePen, Trash2 } from "lucide-preact";
import type { ComponentProps } from "preact";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { conversation, jobs, onEvent, request, send, status } from "../link";
import type { Conversation } from "../protocol";
import { t } from "../text";
import { clock, date } from "../text/format";
import { Button, Dot, Marble } from "../ui";
import { Log } from "./Entries";
import { arranged, drag, fold, inOrder } from "./groups";
import { type Choice, Menu, Sure } from "./Menu";
import "./history.css";

// Requests to the core used here:
//   history.list {}            -> Listed[], newest first
//   history.get {id}           -> Conversation
//   history.delete {id, item?} one entry, or the whole conversation, whose jobs are ended first
//   history.delete {ids}       several conversations
//   history.rename {id, title}
//   history.pin {id, on}
//   history.workspace {ids, path}
//   history.fork {id}          -> the id of the copy
// The open conversation cannot be deleted from, or left, while a task is running.
// `undoable`: files as they were before a change are kept with it, and go with it.
// `broken`: its file cannot be made out, so it can only be deleted.
type Listed = Omit<Conversation, "items"> & { count: number; undoable: boolean; broken?: boolean };

/** The manager window's page of past conversations. `first` is the one to show to begin with. */
export function HistoryPage({ first }: { first?: string }) {
  const now = conversation.value;
  const working = status.value.phase !== "idle" && status.value.phase !== "done";
  const busy = working && !status.value.waiting;
  const [saved, setSaved] = useState<Listed[]>();
  const [picked, setPicked] = useState(first);
  const [other, setOther] = useState<Conversation>();
  const [search, setSearch] = useState("");
  const [error, setError] = useState("");
  /** The one the user was just told how to go on with. */
  const [told, setTold] = useState<string>();
  /** The one that was begun here. It is listed before anything is said in it. */
  const [made, setMade] = useState<string>();
  const [menu, setMenu] = useState<{ of: Listed; x: number; y: number }>();
  const [naming, setNaming] = useState<string>();
  const [asking, setAsking] = useState<Omit<ComponentProps<typeof Sure>, "onClose">>();
  /** While several are chosen: those that are. */
  const [ticked, setTicked] = useState<Set<string>>();
  /** What was just done, for as long as that is being said. */
  const [done, setDone] = useState<{ text: string; at: number }>();
  const list = useRef<HTMLDivElement>(null);
  const wasOpen = useRef(false);
  /** Ends the dragging of a group. */
  const putDown = useRef<() => void>(undefined);
  const dragged = useRef(false);

  const load = () => request<Listed[]>("history.list").then(setSaved, (e: Error) => setError(e.message));
  // The open conversation is followed through its own events; the others only change when it is another one's turn.
  useEffect(() => void load(), [now?.id]);
  useEffect(() => onEvent((e) => {
    if (e.type !== "files") return;
    setOther((o) => o && (o.id !== e.conversation ? o : {
      ...o, items: o.items.map((i) => (i.kind === "result" && i.files ? { ...i, files: i.files.map((f) => e.files.find((n) => n.id === f.id) ?? f) } : i)),
    }));
  }), []);

  // The one asked for may be far down.
  useLayoutEffect(() => {
    if (saved && first) list.current?.querySelector(`[data-id="${first}"]`)?.scrollIntoView({ block: "nearest" });
  }, [!saved]);

  const all = (saved ?? []).filter((c) => c.id !== now?.id);
  const kept = saved?.find((c) => c.id === now?.id);
  if (now && (now.items.length > 0 || kept || now.id === made)) {
    const { items, ...rest } = now;
    const undoable = !!kept?.undoable || items.some((i) => i.kind === "result" && !!i.files?.length);
    all.push({ ...rest, updatedAt: Math.max(rest.updatedAt, items.at(-1)?.at ?? 0), count: items.length, undoable });
    all.sort((a, b) => b.updatedAt - a.updatedAt);
  }
  const wanted = search.trim().toLowerCase();
  const found = all.filter((c) => c.title.toLowerCase().includes(wanted));
  const groups = byFolder(found);
  const id = found.some((c) => c.id === picked) ? picked : found[0]?.id;
  const current = id !== undefined && id === now?.id;
  const broken = found.find((c) => c.id === id && c.broken);
  const stays = (c: Listed) => busy && c.id === now?.id;
  // Also those the search does not show now.
  const chosen = ticked ? all.filter((c) => ticked.has(c.id) && !stays(c)) : [];
  const open = found.filter((c) => !stays(c));
  const every = open.length > 0 && open.every((c) => chosen.includes(c));
  // A search shows all it finds. Otherwise a folded group shows what is picked in it, which is never out of sight.
  const folded = (g: Group) => !wanted && arranged.value.folded.includes(g.key);
  const seen = (g: Group) => (folded(g) ? g.list.filter((c) => (ticked ? chosen.includes(c) : c.id === id)) : g.list);
  const rows = groups.flatMap(seen);
  // What is dragged was measured among the others as they were.
  const shape = groups.map((g) => `${g.key} ${seen(g).length}`).join("\n");
  useLayoutEffect(() => () => putDown.current?.(), [shape]);
  useLayoutEffect(() => {
    if (made && made === now?.id) list.current?.querySelector(`[data-id="${made}"]`)?.scrollIntoView({ block: "nearest" });
  }, [made, now?.id]);

  useEffect(() => {
    if (!id || current || broken) return;
    let late = false;
    request<Conversation>("history.get", { id }).then(
      (c) => late || setOther(c),
      (e: Error) => late || (setError(e.message), void load()),
    );
    return () => void (late = true);
  }, [id, current, !broken]);
  useEffect(() => setTold(undefined), [id, working]);
  const shown = current ? now! : other?.id === id && !broken ? other : undefined;

  const change = async (type: string, args: object, done?: () => void) => {
    setError("");
    let result: unknown;
    try {
      result = await request(type, args);
      done?.();
    } catch (e) {
      setError((e as Error).message);
    }
    await load();
    return result;
  };
  const remove = (item: string) => {
    void change("history.delete", { id, item });
    if (!current) setOther((c) => c && { ...c, items: c.items.filter((i) => i.id !== item) });
  };
  // Its row may have been drawn anew, in another group.
  const focus = (one: string) => requestAnimationFrame(() => list.current?.querySelector<HTMLElement>(`[data-id="${one}"]`)?.focus({ preventScroll: true }));
  const pin = async (c: Listed) => {
    await change("history.pin", { id: c.id, on: !c.pinned });
    focus(c.id);
  };
  const rename = async (c: Listed, title: string | undefined, here: boolean) => {
    if (title) {
      await change("history.rename", { id: c.id, title });
      setOther((o) => (o?.id === c.id ? { ...o, title } : o));
    }
    setNaming(undefined);
    if (here) focus(c.id);
  };
  const fork = async (c: Listed) => {
    const copy = await change("history.fork", { id: c.id });
    if (copy) setPicked(copy as string);
  };
  const begin = async (workspace: string | null) => {
    const fresh = await change("conversation.new", { workspace });
    if (!fresh) return;
    setSearch("");
    setMade(fresh as string);
    setPicked(fresh as string);
    send({ type: "host.bar" });   // where it is talked to
  };
  const say = (text: string) => setDone({ text, at: Date.now() });
  const sayDeleted = () => say(t("history.deleted"));
  const work = async (ids: string[], then?: () => void) => {
    const path = await request("host.pick-folder", {});
    if (path) await change("history.workspace", { ids, path }, () => {
      setOther((o) => (o && ids.includes(o.id) ? { ...o, workspace: path } : o));
      then?.();
      say(t("history.workspaceSet"));
    });
  };
  const tick = (c: Listed) => {
    if (stays(c)) return;
    setTicked((was) => {
      const next = new Set(was);
      if (!next.delete(c.id)) next.add(c.id);
      return next;
    });
  };
  /** What else goes when these are deleted. */
  const losses = (gone: Listed[]) => (
    <>
      {jobs.value.some((j) => j.state !== "left" && j.state !== "offer" && gone.some((c) => c.id === j.conversation)) && <p>{t("history.stopsJobs")}</p>}
      {gone.some((c) => c.undoable) && <p>{t("history.losesFiles")}</p>}
    </>
  );
  const askDelete = (c: { id: string; title: string }) => setAsking({
    title: t("history.delete.title"), yes: t("common.delete"), onYes: () => void change("history.delete", { id: c.id }, sayDeleted),
    about: <><p class="which">{c.title}</p><p>{t("history.delete.about")}</p>{losses(all.filter((a) => a.id === c.id))}</>,
  });
  const askDeleteChosen = () => setAsking({
    title: t("history.deleteChosen", { count: chosen.length }), yes: t("common.delete"),
    onYes: () => void change("history.delete", { ids: chosen.map((c) => c.id) }, () => (setTicked(undefined), sayDeleted())),
    about: <><ul>{chosen.map((c) => <li key={c.id}>{c.title}</li>)}</ul><p>{t("history.delete.about")}</p>{losses(chosen)}</>,
  });
  const choices = (c: Listed): Choice[] => [
    { name: t("history.several"), icon: <ListChecks size={15} />, key: "s", go: () => (setTicked(new Set(stays(c) ? [] : [c.id])), focus(c.id)) },
    ...(c.broken ? [] : [
      { name: c.pinned ? t("history.unpin") : t("history.pin"), icon: c.pinned ? <PinOff size={15} /> : <Pin size={15} />, key: "p", go: () => void pin(c) },
      { name: t("history.rename"), icon: <Pencil size={15} />, key: "r", go: () => setNaming(c.id) },
      { name: t("history.setWorkspace"), icon: <FolderInput size={15} />, key: "w", go: () => void work([c.id]) },
      ...(c.count === 0 ? [] : [{ name: t("history.fork"), icon: <GitFork size={15} />, key: "f", go: () => void fork(c) }]),
    ]),
    { name: t("common.delete"), icon: <Trash2 size={15} />, key: "Backspace", danger: true, not: stays(c) ? t("history.stopFirst") : undefined, go: () => askDelete(c) },
  ];
  const goOn = async () => {
    // The one that is open is only shown again: opening is refused while it is being worked on.
    if (current) send({ type: "host.bar" });
    else {
      try {
        await request("conversation.open", { id });
      } catch (e) {
        return setError((e as Error).message);
      }
    }
    setTold(id);
  };
  const move = (e: KeyboardEvent) => {
    if (ticked && e.key === "Escape") return setTicked(undefined);
    const step = e.key === "ArrowDown" ? 1 : e.key === "ArrowUp" ? -1 : 0;
    const from = ticked ? (document.activeElement as HTMLElement).dataset.id : id;
    const next = rows[rows.findIndex((c) => c.id === from) + step];
    if (!step || !next) return;
    e.preventDefault();
    if (!ticked) setPicked(next.id);
    list.current!.querySelector<HTMLElement>(`[data-id="${next.id}"]`)!.focus();
  };

  if (!saved) return error ? <p class="nothing" role="alert">{error}</p> : null;
  return (
    <div class="history">
      <aside>
        <label class="search">
          <Search size={14} aria-hidden="true" />
          <input class="field" type="search" placeholder={t("history.search")} aria-label={t("history.search")} value={search} onInput={(e) => setSearch(e.currentTarget.value)} />
        </label>
        <button type="button" class="new" aria-disabled={busy || !!ticked} data-hint={busy ? t("history.busy") : undefined} onClick={() => !busy && !ticked && void begin(null)}>
          <SquarePen size={15} aria-hidden="true" />{t("common.newChat")}
        </button>
        <div class="list" ref={list} role="listbox" aria-multiselectable={!!ticked} aria-label={t("tabs.history")} onKeyDown={move}>
          {groups.map((g) => (
            <div key={g.key} role="group" aria-label={g.path ?? g.name} data-group={g.pinned ? undefined : g.key}>
              <button type="button" class="folder" data-line data-hint={g.path} aria-expanded={wanted ? undefined : !folded(g)}
                onPointerDown={(e) => {
                  dragged.current = false;
                  if (!wanted) putDown.current = drag(e, list.current!, () => (dragged.current = true));
                }}
                onClick={() => {
                  if (!wanted && !dragged.current) fold(g.key);
                  dragged.current = false;
                }}>
                {g.pinned ? <Pin size={13} /> : g.path && <Folder size={13} />}<span>{g.name}</span>{g.within && <small>{g.within}</small>}
                {!wanted && (folded(g) ? <ChevronRight size={14} /> : <ChevronDown size={14} />)}
              </button>
              {!g.pinned && !ticked && (
                <Button look="quiet" class="begin" icon={<Plus size={16} />} label={busy ? t("history.busy") : g.path ? t("history.newHere") : t("history.newWithout")}
                  aria-label={g.path ? t("history.newIn", { name: g.name }) : t("history.newWithout")} aria-disabled={busy} onClick={() => !busy && void begin(g.path ?? null)} />
              )}
              {seen(g).map((c) => (
                <div key={c.id} class={ticked ? "one several" : menu?.of.id === c.id ? "one open" : "one"} role="presentation" data-line onContextMenu={(e) => {
                  if (naming === c.id) return;
                  e.preventDefault();
                  if (!ticked) setMenu({ of: c, x: e.clientX, y: e.clientY });
                }}>
                  {naming === c.id ? <Title now={c.title} onDone={(title, here) => void rename(c, title, here)} /> : (
                    <>
                      <button type="button" role="option" data-id={c.id} aria-selected={ticked ? chosen.includes(c) : c.id === id} aria-haspopup={ticked ? undefined : "menu"}
                        aria-disabled={ticked && stays(c)} tabIndex={ticked || c.id === id ? 0 : -1}
                        data-hint={[c.title, g.pinned && c.workspace, day(c.updatedAt), ticked && stays(c) && t("history.stopFirst")].filter(Boolean).join("\n")}
                        onClick={() => (ticked ? tick(c) : setPicked(c.id))}>
                        {ticked && <span class="tick" aria-hidden="true"><Check size={12} strokeWidth={3} /></span>}
                        {c.id === now?.id && working && <Dot phase={status.value.phase} />}{c.title}
                      </button>
                      {/* A press here while its menu is open has already closed it. */}
                      {!ticked && <Button look="quiet" class="more" icon={<Ellipsis size={16} />} label={t("common.more")} aria-label={t("common.moreOf", { name: c.title })} tabIndex={-1}
                        onPointerDown={() => (wasOpen.current = menu?.of.id === c.id)}
                        onClick={(e: MouseEvent) => {
                          const r = (e.currentTarget as Element).getBoundingClientRect();
                          if (!wasOpen.current) setMenu({ of: c, x: r.left, y: r.bottom + 2 });
                          wasOpen.current = false;
                        }} />}
                    </>
                  )}
                </div>
              ))}
            </div>
          ))}
          {found.length === 0 && all.length > 0 && <p class="none">{t("history.notFound", { words: search.trim() })}</p>}
        </div>
        <footer>
          {ticked ? (
            <>
              <div class="which">
                <button type="button" role="checkbox" class="all" aria-checked={every ? true : chosen.length > 0 ? "mixed" : false} aria-disabled={open.length === 0}
                  onClick={() => setTicked(new Set(every ? [] : [...chosen, ...open].map((c) => c.id)))}>
                  <span class="tick" aria-hidden="true">{every ? <Check size={12} strokeWidth={3} /> : <Minus size={12} strokeWidth={3} />}</span>{t("history.all")}
                </button>
                {chosen.length > 0 && <small>{t("history.chosen", { count: chosen.length })}</small>}
                <Button look="quiet" onClick={() => setTicked(undefined)}>{t("common.cancel")}</Button>
              </div>
              <div class="do">
                <Button icon={<FolderInput size={17} />} label={t("history.setWorkspace")} data-hint-now aria-disabled={chosen.length === 0}
                  onClick={() => chosen.length > 0 && void work(chosen.map((c) => c.id), () => setTicked(undefined))} />
                <Button look="danger" icon={<Trash2 size={17} />} label={t("common.delete")} data-hint-now aria-disabled={chosen.length === 0}
                  onClick={() => chosen.length > 0 && askDeleteChosen()} />
              </div>
            </>
          ) : <p>{t("history.kept")}</p>}
        </footer>
      </aside>
      <section data-workspace={shown?.workspace}>
        {error && <p class="error" role="alert">{error}</p>}
        {shown && (
          <>
            <header>
              <div class="name">
                <h1 data-hint={shown.title}>{shown.title}</h1>
                {shown.workspace && <p data-hint={t("history.workspace", { workspace: shown.workspace })}><Folder size={13} aria-hidden="true" /><span>{shown.workspace}</span></p>}
              </div>
            </header>
            <Log key={shown.id} items={shown.items} conversation={shown.id} follow={current && working} onDelete={current && busy ? undefined : remove}
              doing={current && status.value.phase === "working" ? status.value.action : undefined} />
            {!(current && busy) && (
              <div class="go-on">
                {current && (told === id || shown.items.length === 0) ? <p role="status">{t("history.told")}</p>
                  : <Button look="primary" icon={<ArrowRight size={16} />} disabled={busy} data-hint={busy ? t("history.busy") : undefined} onClick={goOn}>{t("history.goOn")}</Button>}
              </div>
            )}
          </>
        )}
        {broken && (
          <div class="nothing">
            <FileX size={28} strokeWidth={1.5} aria-hidden="true" />
            <p>{t("history.broken.title")}</p>
            <p>{t("history.broken.about", { file: broken.id + ".json" })}</p>
            <Button look="quiet" icon={<Trash2 size={14} />} onClick={() => askDelete(broken)}>{t("common.delete")}</Button>
          </div>
        )}
        {all.length === 0 && (
          <div class="nothing">
            <Marble size={72} />
            <p>{t("history.empty.title")}</p>
            <p>{t("history.empty.about")}</p>
          </div>
        )}
      </section>
      {menu && <Menu key={`${menu.of.id} ${menu.x} ${menu.y}`} label={menu.of.title} at={menu} choices={choices(menu.of)} onClose={() => setMenu((m) => (m === menu ? undefined : m))} />}
      {asking && <Sure {...asking} onClose={() => setAsking(undefined)} />}
      {done && (
        <p key={done.at} class="done-now glass" role="status" onAnimationEnd={() => setDone(undefined)}><CircleCheck size={18} aria-hidden="true" />{done.text}</p>
      )}
    </div>
  );
}

interface Group { key: string; pinned?: boolean; path?: string; name: string; within?: string; list: Listed[] }

const parts = (path: string) => path.split(/[\\/]/).filter(Boolean);

/** The pinned conversations, then the others by workspace. They come newest first, so the groups do too, until the user puts them in an order. */
function byFolder(all: Listed[]): Group[] {
  const groups = new Map<string, Group>();
  for (const c of all) {
    if (c.pinned) continue;
    const way = parts(c.workspace ?? "");
    const key = way.join("\\").toLowerCase();
    if (!groups.has(key)) groups.set(key, { key, path: c.workspace || undefined, name: way.at(-1) ?? t("history.noWorkspace"), list: [] });
    groups.get(key)!.list.push(c);
  }
  const found = inOrder([...groups.values()]);
  // Folders of the same name are told apart by the one they are in.
  for (const g of found)
    if (g.path && found.some((o) => o !== g && o.path && o.name.toLowerCase() === g.name.toLowerCase()))
      g.within = parts(g.path).slice(0, -1).join("\\");
  const pinned = all.filter((c) => c.pinned);
  return pinned.length > 0 ? [{ key: "pinned:", pinned: true, name: t("history.pinned"), list: pinned }, ...found] : found;
}

function day(at: number) {
  const d = new Date(at);
  const midnight = new Date().setHours(0, 0, 0, 0);
  const time = clock(d);
  if (at >= midnight) return time;
  if (at >= midnight - 86400000) return t("time.yesterday", { time });
  const year = d.getFullYear() === new Date().getFullYear() ? undefined : "numeric";
  return date(d, { year, month: "short", day: "numeric" });
}

/** The title turned into a box, until it is saved with Enter or by going elsewhere, or left with Esc. */
function Title({ now, onDone }: { now: string; /** `here`: by a key, so the focus is still here. */ onDone: (title: string | undefined, here: boolean) => void }) {
  const box = useRef<HTMLInputElement>(null);
  const over = useRef(false);
  useLayoutEffect(() => {
    box.current!.focus();
    box.current!.select();
  }, []);
  const end = (save: boolean, here: boolean) => {
    if (over.current) return;
    over.current = true;
    const title = box.current!.value.trim();
    onDone(save && title && title !== now ? title : undefined, here);
  };
  return (
    <input ref={box} class="field" aria-label={t("history.name")} defaultValue={now} onBlur={() => end(true, false)} onKeyDown={(e) => {
      e.stopPropagation();   // the arrows are the list's
      if (e.key === "Enter" && !e.isComposing) end(true, true);
      if (e.key === "Escape" && !e.isComposing) end(false, true);
    }} />
  );
}
