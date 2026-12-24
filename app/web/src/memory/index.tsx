import { signal, useSignal } from "@preact/signals";
import { AppWindow, CheckCheck, Inbox, MessageCircle, Route, RotateCcw, SlidersHorizontal, X } from "lucide-preact";
import type { ComponentChildren } from "preact";
import { useEffect } from "preact/hooks";
import { type Choice, More } from "../history/Menu";
import { connected, onEvent, proposals, request } from "../link";
import type { Page } from "../protocol";
import { Button } from "../ui";
import { ChangeBar } from "./changes";
import { Chat } from "./chat";
import { change, changes, chatOn, chatOpen, data, draftsOn, failure, notice, overview, page, type PageId, reload, reviews, select } from "./data";
import { Entries, freshOn, Prefs, restore } from "./entries";
import "./memory.css";
import { refocus, spaced } from "./parts";
import { Proposals } from "./proposals";
import { Review, ReviewBar } from "./review";
import { Rules } from "./rules";
import { Words } from "./words";

const MANY_APPS = 10;   // from here on, a box to search them

/** The manager window's page of memories and rules. Each new `page` is a wish to go there, the same place again too. */
export function MemoryPage({ page: wanted }: { page: Page }) {
  useEffect(() => {
    if (wanted.tab === "proposals") select("proposals");
    else if (wanted.app) select("app:" + wanted.app);
    else void reload();
  }, [wanted]);
  useEffect(() => {
    const stop = onEvent((e) => {
      if (e.type === "memory.changed") void reload();
    });
    const again = () => void reload();
    window.addEventListener("focus", again);
    return () => {
      stop();
      window.removeEventListener("focus", again);
    };
  }, []);
  // After the core was away, whatever is shown may be old.
  useEffect(() => {
    if (connected.value) void reload();
  }, [connected.value]);

  if (!overview.value || !page.value)
    return failure.value ? <div class="memory"><Failure /></div> : null;
  return (
    <div class={chatOpen.value ? "memory talking" : "memory"}>
      <Side />
      <Main at={page.value} />
      {chatOpen.value && <Chat at={page.value} />}
    </div>
  );
}

function Failure() {
  return (
    <div class="m-failure" role="alert">
      <p>{failure.value}</p>
      <Button onClick={() => void reload()}>再试一次</Button>
    </div>
  );
}

/** By app; null for one without. */
const icons = signal<Record<string, string | null>>({});

function AppIcon({ id }: { id: string }) {
  useEffect(() => {
    if (icons.value[id]) return;
    const keep = (icon: string | null) => (icons.value = { ...icons.value, [id]: icon });
    request("host.app-icon", { app: id }).then(keep, () => keep(null));
  }, [id]);
  const icon = icons.value[id];
  // Until it is known, only its place: a stand-in would be seen changing.
  if (icon === undefined) return <span class="m-icon" />;
  return icon ? <img class="m-icon" src={icon} alt="" /> : <AppWindow size={16} />;
}

function Side() {
  const search = useSignal("");
  const at = page.value!;
  const known = overview.value!.apps;
  // Opened for an app nothing is known about yet.
  const apps = at.startsWith("app:") && !known.some((a) => a.id === at.slice(4)) && data.value?.page === at
    ? [...known, { id: at.slice(4), name: data.value.name, fresh: 0 }] : known;
  const found = apps.filter((a) => (a.name + a.id).toLowerCase().includes(search.value.trim().toLowerCase()));
  const item = (id: PageId, name: string, icon: ComponentChildren, mark?: ComponentChildren) => (
    <button key={id} type="button" class="m-item" aria-current={at === id ? "page" : undefined} onClick={() => select(id)}>
      {icon}
      <span class="m-name" data-hint={name}>{name}</span>
      {draftsOn(id).some(([, x]) => x.touched) && <span class="m-draft">草稿</span>}
      {chatOn(id).busy ? <span class="m-draft">思考中</span> : changes.value.some((c) => c.page === id) && <span class="m-draft">未保存</span>}
      {mark}
    </button>
  );
  return (
    <nav class="m-side" aria-label="记忆与规则">
      {item("proposals", "待确认", <Inbox size={16} />, proposals.value > 0 && <span class="m-count" aria-label={`${proposals.value} 条`}>{proposals.value}</span>)}
      {item("prefs", "通用偏好", <SlidersHorizontal size={16} />)}
      {item("flows", "任务流程", <Route size={16} />)}
      <h2>软件</h2>
      {apps.length > MANY_APPS && (
        <input class="field" type="search" aria-label="找软件" placeholder="找软件" value={search.value} onInput={(e) => (search.value = e.currentTarget.value)} />
      )}
      {found.map((a) => item(`app:${a.id}`, a.name, <AppIcon id={a.id} />, a.fresh > 0 && <span class="m-fresh" data-hint={`${a.fresh} 条新的`}>{a.fresh} 新</span>))}
      {apps.length === 0 && <p class="m-none">助手用过的软件会列在这里。</p>}
      {apps.length > 0 && found.length === 0 && <p class="m-none">没有找到。</p>}
    </nav>
  );
}

const NAMES: Record<PageId, string> = { proposals: "待确认", prefs: "通用偏好", flows: "任务流程" };

function Main({ at }: { at: PageId }) {
  const d = data.value?.page === at ? data.value : null;
  const offered = reviews.value[at];
  const more: Choice[] = [
    ...(d && freshOn() > 0 ? [{ name: "全部标为看过", icon: <CheckCheck size={15} />, key: "a", go: () => void change("memory.seen", { page: at }) }] : []),
    ...(d?.restorable ? [{ name: "恢复预装内容", icon: <RotateCcw size={15} />, key: "r", go: () => void restore(at) }] : []),
  ];
  return (
    <div class="m-main">
      <div class="m-scroll" key={`${at}${offered ? ":review" : ""}`}>
        <div class="m-page">
          <header class="m-top">
            <h1 tabIndex={-1}>{NAMES[at] ?? d?.name ?? ""}</h1>
            {!offered && more.length > 0 && <More label="这一页的更多操作" choices={more} />}
            {!chatOpen.value && <Button icon={<MessageCircle size={14} />} onClick={() => (chatOpen.value = true)}>和助手讨论</Button>}
          </header>
          {failure.value ? <Failure /> : offered ? <Review offer={offered} /> : at === "proposals" ? <Proposals /> : d && (
            <>
              {d.bad.map((b) => <div key={b.path} class="m-hint bad"><b>{b.path.split("/").at(-1)}</b>{b.why}。</div>)}
              {at === "prefs" ? <><Prefs data={d} /><Rules data={d} /><Words data={d} /></>
                : at === "flows" ? (
                  <Entries data={d} group="preference" title="流程" add="添加流程"
                    empty="还没有。把常做的事按步骤写下来，以后只要说名字，助手就照着做。" />
                ) : (
                  <>
                    <Rules data={d} />
                    <Entries data={d} group="experience" title="经验" add="添加经验"
                      empty={`还没有。助手操作${spaced(d.name)}时摸索出的做法会记在这里，你也可以自己写。`} />
                    <Entries data={d} group="preference" title="称呼与偏好" add="添加"
                      empty={`还没有。可以写上你在${spaced(d.name)}里的习惯，或常说的文件、联系人指的是哪个。`} />
                    <Words data={d} />
                  </>
                )}
            </>
          )}
        </div>
      </div>
      <div class="m-foot">
        {notice.value && (
          <div class={`m-notice${notice.value.bad ? " bad" : ""}`} role={notice.value.bad ? "alert" : "status"}>
            <span class="m-grow">{notice.value.text}</span>
            {notice.value.to && <Button look="quiet" onClick={() => (select(notice.value!.to!), refocus())}>去看看</Button>}
            <Button look="quiet" icon={<X size={14} />} label="关闭" onClick={() => (notice.value = null)} />
          </div>
        )}
        {offered ? <ReviewBar page={at} offer={offered} /> : <ChangeBar at={at} />}
      </div>
    </div>
  );
}
