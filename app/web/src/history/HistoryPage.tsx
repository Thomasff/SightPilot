import { ArrowRight, Ellipsis, FileX, Folder, GitFork, Pencil, Pin, PinOff, Search, Trash2 } from "lucide-preact";
import type { ComponentProps } from "preact";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { conversation, jobs, onEvent, request, send, status } from "../link";
import type { Conversation } from "../protocol";
import { Button, Dot, Marble } from "../ui";
import { Log } from "./Entries";
import { type Choice, Menu, Sure } from "./Menu";
import "./history.css";

// Requests to the core used here:
//   history.list {}            -> Listed[], newest first
//   history.get {id}           -> Conversation
//   history.delete {id, item?} one entry, or the whole conversation, whose jobs are ended first
//   history.rename {id, title}
//   history.pin {id, on}
//   history.fork {id}          -> the id of the copy
//   history.clear {}
// The open conversation cannot be deleted from, or left, while a task is running.
// `undoable`: files as they were before a change are kept with it, and go with it.
// `broken`: its file cannot be made out, so it can only be deleted.
type Listed = Omit<Conversation, "items"> & { count: number; undoable: boolean; broken?: boolean };

const BUSY = "任务还在进行，先停止再试";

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
  const [menu, setMenu] = useState<{ of: Listed; x: number; y: number }>();
  const [naming, setNaming] = useState<string>();
  const [asking, setAsking] = useState<Omit<ComponentProps<typeof Sure>, "onClose">>();
  const list = useRef<HTMLDivElement>(null);
  const wasOpen = useRef(false);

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
  if (now && now.items.length > 0) {
    const { items, ...rest } = now;
    const undoable = !!saved?.find((c) => c.id === now.id)?.undoable || items.some((i) => i.kind === "result" && !!i.files?.length);
    all.push({ ...rest, updatedAt: Math.max(rest.updatedAt, items.at(-1)!.at), count: items.length, undoable });
    all.sort((a, b) => b.updatedAt - a.updatedAt);
  }
  const wanted = search.trim().toLowerCase();
  const found = all.filter((c) => c.title.toLowerCase().includes(wanted));
  const groups = byFolder(found);
  const rows = groups.flatMap((g) => g.list);
  const id = found.some((c) => c.id === picked) ? picked : found[0]?.id;
  const current = id !== undefined && id === now?.id;
  const broken = found.find((c) => c.id === id && c.broken);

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

  const change = async (type: string, args: object) => {
    setError("");
    let result: unknown;
    try {
      result = await request(type, args);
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
  /** What else goes when these are deleted. */
  const losses = (gone: Listed[]) => (
    <>
      {jobs.value.some((j) => j.state !== "left" && j.state !== "offer" && gone.some((c) => c.id === j.conversation)) && <p>后台还在做的工作会先停下。</p>}
      {gone.some((c) => c.undoable) && <p>助手改过的文件会保持现在的样子，删除后就不能再撤回那些改动了。</p>}
    </>
  );
  const askDelete = (c: { id: string; title: string }) => setAsking({
    title: "删除这个对话？", yes: "删除", onYes: () => void change("history.delete", { id: c.id }),
    about: <><p class="which">{c.title}</p><p>记录只存在本机，删除后不能恢复。</p>{losses(all.filter((a) => a.id === c.id))}</>,
  });
  const choices = (c: Listed): Choice[] => [
    ...(c.broken ? [] : [
      { name: c.pinned ? "取消置顶" : "置顶", icon: c.pinned ? <PinOff size={15} /> : <Pin size={15} />, key: "p", go: () => void pin(c) },
      { name: "重命名", icon: <Pencil size={15} />, key: "r", go: () => setNaming(c.id) },
      { name: "分叉", icon: <GitFork size={15} />, key: "f", go: () => void fork(c) },
    ]),
    { name: "删除", icon: <Trash2 size={15} />, key: "Backspace", danger: true, not: busy && c.id === now?.id ? "先停止任务" : undefined, go: () => askDelete(c) },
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
    const step = e.key === "ArrowDown" ? 1 : e.key === "ArrowUp" ? -1 : 0;
    const next = rows[rows.findIndex((c) => c.id === id) + step];
    if (!step || !next) return;
    e.preventDefault();
    setPicked(next.id);
    list.current!.querySelector<HTMLElement>(`[data-id="${next.id}"]`)!.focus();
  };

  if (!saved) return error ? <p class="nothing" role="alert">{error}</p> : null;
  return (
    <div class="history">
      <aside>
        <label class="search">
          <Search size={14} aria-hidden="true" />
          <input class="field" type="search" placeholder="搜索标题" aria-label="搜索标题" value={search} onInput={(e) => setSearch(e.currentTarget.value)} />
        </label>
        <div class="list" ref={list} role="listbox" aria-label="对话" onKeyDown={move}>
          {groups.map((g) => (
            <div key={g.key} role="group" aria-label={g.path ?? g.name}>
              <p class="folder" aria-hidden="true" data-hint={g.path}>
                {g.pinned ? <Pin size={13} /> : g.path && <Folder size={13} />}<span>{g.name}</span>{g.within && <small>{g.within}</small>}
              </p>
              {g.list.map((c) => (
                <div key={c.id} class={menu?.of.id === c.id ? "one open" : "one"} role="presentation" onContextMenu={(e) => {
                  if (naming === c.id) return;
                  e.preventDefault();
                  setMenu({ of: c, x: e.clientX, y: e.clientY });
                }}>
                  {naming === c.id ? <Title now={c.title} onDone={(title, here) => void rename(c, title, here)} /> : (
                    <>
                      <button type="button" role="option" data-id={c.id} aria-selected={c.id === id} aria-haspopup="menu" tabIndex={c.id === id ? 0 : -1}
                        data-hint={[c.title, g.pinned && c.workspace, day(c.updatedAt)].filter(Boolean).join("\n")} onClick={() => setPicked(c.id)}>
                        {c.id === now?.id && working && <Dot phase={status.value.phase} />}{c.title}
                      </button>
                      {/* A press here while its menu is open has already closed it. */}
                      <Button look="quiet" class="more" icon={<Ellipsis size={16} />} label="更多" aria-label={`“${c.title}”的更多操作`} tabIndex={-1}
                        onPointerDown={() => (wasOpen.current = menu?.of.id === c.id)}
                        onClick={(e: MouseEvent) => {
                          const r = (e.currentTarget as Element).getBoundingClientRect();
                          if (!wasOpen.current) setMenu({ of: c, x: r.left, y: r.bottom + 2 });
                          wasOpen.current = false;
                        }} />
                    </>
                  )}
                </div>
              ))}
            </div>
          ))}
          {found.length === 0 && all.length > 0 && <p class="none">没有标题含“{search.trim()}”的对话</p>}
        </div>
        <footer>
          <p>只存在本机，截图不保存。</p>
          {all.length > 0 && (
            <Button look="quiet" icon={<Trash2 size={14} />} disabled={busy} data-hint={busy ? BUSY : undefined} onClick={() => setAsking({
              title: `删除全部 ${all.length} 个对话？`, yes: "全部删除", onYes: () => void change("history.clear", {}),
              about: <><p>记录只存在本机，删除后不能恢复。记忆与规则不受影响。</p>{losses(all)}</>,
            })}>全部删除</Button>
          )}
        </footer>
      </aside>
      <section data-workspace={shown?.workspace}>
        {error && <p class="error" role="alert">{error}</p>}
        {shown && (
          <>
            <header>
              <div class="name">
                <h1 data-hint={shown.title}>{shown.title}</h1>
                {shown.workspace && <p data-hint={`工作区：${shown.workspace}`}><Folder size={13} aria-hidden="true" /><span>{shown.workspace}</span></p>}
              </div>
            </header>
            <Log key={shown.id} items={shown.items} conversation={shown.id} follow={current && working} onDelete={current && busy ? undefined : remove}
              doing={current && status.value.phase === "working" ? status.value.action : undefined} />
            {!(current && busy) && (
              <div class="go-on">
                {current && told === id ? <p role="status">现在与助手对话即可继续</p>
                  : <Button look="primary" icon={<ArrowRight size={16} />} disabled={busy} data-hint={busy ? BUSY : undefined} onClick={goOn}>继续这个对话</Button>}
              </div>
            )}
          </>
        )}
        {broken && (
          <div class="nothing">
            <FileX size={28} strokeWidth={1.5} aria-hidden="true" />
            <p>这个对话读不出来</p>
            <p>它的文件坏了，或者暂时打不开。文件还在 history 文件夹里，名字是 {broken.id}.json。其他对话不受影响。</p>
            <Button look="quiet" icon={<Trash2 size={14} />} onClick={() => askDelete(broken)}>删除</Button>
          </div>
        )}
        {all.length === 0 && (
          <div class="nothing">
            <Marble size={72} />
            <p>还没有对话</p>
            <p>在状态条里说要做什么，说过的话和做过的步骤会记在这里。</p>
          </div>
        )}
      </section>
      {menu && <Menu key={`${menu.of.id} ${menu.x} ${menu.y}`} label={menu.of.title} at={menu} choices={choices(menu.of)} onClose={() => setMenu((m) => (m === menu ? undefined : m))} />}
      {asking && <Sure {...asking} onClose={() => setAsking(undefined)} />}
    </div>
  );
}

interface Group { key: string; pinned?: boolean; path?: string; name: string; within?: string; list: Listed[] }

const parts = (path: string) => path.split(/[\\/]/).filter(Boolean);

/** The pinned conversations, then the others by workspace. They come newest first, so the groups do too: each stands where its newest one was. */
function byFolder(all: Listed[]): Group[] {
  const groups = new Map<string, Group>();
  for (const c of all) {
    if (c.pinned) continue;
    const way = parts(c.workspace ?? "");
    const key = way.join("\\").toLowerCase();
    if (!groups.has(key)) groups.set(key, { key, path: c.workspace || undefined, name: way.at(-1) ?? "没选工作区", list: [] });
    groups.get(key)!.list.push(c);
  }
  const found = [...groups.values()];
  // Folders of the same name are told apart by the one they are in.
  for (const g of found)
    if (g.path && found.some((o) => o !== g && o.path && o.name.toLowerCase() === g.name.toLowerCase()))
      g.within = parts(g.path).slice(0, -1).join("\\");
  const pinned = all.filter((c) => c.pinned);
  return pinned.length > 0 ? [{ key: "pinned:", pinned: true, name: "置顶", list: pinned }, ...found] : found;
}

function day(at: number) {
  const d = new Date(at);
  const midnight = new Date().setHours(0, 0, 0, 0);
  const time = d.toLocaleTimeString("zh-CN", { hour: "2-digit", minute: "2-digit" });
  if (at >= midnight) return time;
  if (at >= midnight - 86400000) return `昨天 ${time}`;
  const year = d.getFullYear() === new Date().getFullYear() ? undefined : "numeric";
  return d.toLocaleDateString("zh-CN", { year, month: "long", day: "numeric" });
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
    <input ref={box} class="field" aria-label="标题" defaultValue={now} onBlur={() => end(true, false)} onKeyDown={(e) => {
      e.stopPropagation();   // the arrows are the list's
      if (e.key === "Enter" && !e.isComposing) end(true, true);
      if (e.key === "Escape" && !e.isComposing) end(false, true);
    }} />
  );
}
